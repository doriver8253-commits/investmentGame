using System;
using System.Collections.Generic;
using System.Linq;
using BlackWhale.Shared;

namespace BlackWhale.Rules
{
    public sealed partial class MarketService : IStockMarketSystem, IDeveloperCheckpoint
    {
        private sealed class Slot
        {
            public string Claim;
            public bool Active;
            public bool IsShort;
            public Interval[] Plan = Array.Empty<Interval>();
            /// <summary>실시간 매수: 진입한 시점의 공개 일차(ProcessedDay). 해당 일차 종가로 즉시 체결된다. -1 = 실시간 매수 아님.</summary>
            public int BoughtDay = -1;
            /// <summary>이 주식의 매수가(0일 대비 bps) = 산 날 봉의 종가(양봉이면 맨 위, 음봉이면 맨 아래). 봉이 닫힌 뒤 정해진다.</summary>
            public int EntryBps;
        }
        private readonly Dictionary<string, List<StockFill>> fills = InvestmentRules.CompanyIds.ToDictionary(id => id, id => new List<StockFill>());
        private bool liveTrading;
        public int ProcessedDay { get; private set; }
        public int ShortLiquidatedThisTurn => StockEnabled ? stockPlayers.Values.Sum(p => p.ShortLiquidatedCompanies.Count) : 0;
        private sealed class StockPlayer
        {
            public readonly Dictionary<string, int> Shares = InvestmentRules.CompanyIds.ToDictionary(c => c, c => 0);
            public readonly Dictionary<string, int> Streak = InvestmentRules.CompanyIds.ToDictionary(c => c, c => 0);
            public readonly List<string> Augments = new List<string>();
            // 이번 게임에서 한 번이라도 고른 증강. 다음 증강 선택 후보에서 빠진다.
            public readonly List<string> PastAugments = new List<string>();
            public string[] Candidates = new string[0];
            public string[] CandidateDeck = Array.Empty<string>();
            public bool[] CandidateRerolled = Array.Empty<bool>();
            public int DownturnEntries;
            public int DiversifyDays;
            public readonly HashSet<string> EnteredDownturns = new HashSet<string>();
            public readonly HashSet<string> ConvertedDownturns = new HashSet<string>();
            public bool Chosen = true, PriorityUsed;
            public string Focus;
            public readonly Slot[] Slots = Enumerable.Range(0, StockRules.Slots).Select(i => new Slot()).ToArray();
            public readonly Dictionary<string, int[]> DailyQuantity = InvestmentRules.CompanyIds.ToDictionary(id => id, id => new int[31]);
            public readonly Dictionary<string, decimal> Gain = InvestmentRules.CompanyIds.ToDictionary(id => id, id => 0m);
            public readonly Dictionary<string, decimal> HiddenGain = InvestmentRules.CompanyIds.ToDictionary(id => id, id => 0m);
            // 대주주: 10주 초과분(11~15주 중 초과 1~5주)의 등락만 별도 누적
            public readonly Dictionary<string, decimal> MajorGain = InvestmentRules.CompanyIds.ToDictionary(id => id, id => 0m);
            // 연속 보유 세션별 손익 및 전량 청산 시 확정된 추가 보너스(앞 단타 수익 누수·중복 지급 차단)
            public readonly Dictionary<string, decimal> SessionGain = InvestmentRules.CompanyIds.ToDictionary(id => id, id => 0m);
            public readonly Dictionary<string, decimal> RealizedBonusGain = InvestmentRules.CompanyIds.ToDictionary(id => id, id => 0m);
            // 장기 투자의 힘·분할 매수: 이번 턴 보너스를 이미 확정 적용받은 기업(최대 2기업 제한)
            public readonly HashSet<string> LongTermAppliedCompanies = new HashSet<string>();
            public readonly HashSet<string> SteadyBuyAppliedCompanies = new HashSet<string>();
            // 하락장 탐색기: 현재 매도 세션의 2.5배 적용 누적 수익률 및 -50% 강제 종료 기업
            public readonly Dictionary<string, decimal> ShortReturn = InvestmentRules.CompanyIds.ToDictionary(id => id, id => 0m);
            public readonly HashSet<string> ShortLiquidatedCompanies = new HashSet<string>();
            // New augment progress is tracked per continuous holding session. A full sell starts a new session.
            public readonly Dictionary<string, HashSet<int>> AugmentBuyDays = InvestmentRules.CompanyIds.ToDictionary(id => id, id => new HashSet<int>());
            public readonly Dictionary<string, int> AugmentHeldDays = InvestmentRules.CompanyIds.ToDictionary(id => id, id => 0);
            public readonly HashSet<string> AugmentSoldCompanies = new HashSet<string>();
            public readonly Dictionary<string, long> RealizedAugmentBonus = InvestmentRules.CompanyIds.ToDictionary(id => id, id => 0L);
            public Interval[] BankPlan = Array.Empty<Interval>();
            public int Discount, OpportunityTurn, PendingDiscount;
            public int DraftSharesRemaining = StockRules.SharesPerPick;
        }
        private readonly Dictionary<string, StockPlayer> stockPlayers = new Dictionary<string, StockPlayer>();
        private readonly Dictionary<int, Dictionary<string, Dictionary<string, int>>> stockHistory = new Dictionary<int, Dictionary<string, Dictionary<string, int>>>();
        private int stockSeed;
        private static StockPlayer CopyStockPlayer(StockPlayer original)
        {
            var copy = new StockPlayer { Chosen = original.Chosen, PriorityUsed = original.PriorityUsed, Focus = original.Focus,
                Candidates = (string[])original.Candidates.Clone(), BankPlan = Copy(original.BankPlan),
                Discount = original.Discount, OpportunityTurn = original.OpportunityTurn, PendingDiscount = original.PendingDiscount,
                DraftSharesRemaining = original.DraftSharesRemaining };
            copy.Augments.AddRange(original.Augments);
            copy.PastAugments.AddRange(original.PastAugments);
            copy.CandidateDeck = (string[])original.CandidateDeck.Clone();
            copy.CandidateRerolled = (bool[])original.CandidateRerolled.Clone();
            copy.DownturnEntries = original.DownturnEntries;
            copy.DiversifyDays = original.DiversifyDays;
            copy.EnteredDownturns.UnionWith(original.EnteredDownturns);
            copy.ConvertedDownturns.UnionWith(original.ConvertedDownturns);
            foreach (var company in InvestmentRules.CompanyIds) {
                copy.Shares[company] = original.Shares[company]; copy.Streak[company] = original.Streak[company];
                copy.Gain[company] = original.Gain[company]; copy.HiddenGain[company] = original.HiddenGain[company];
                copy.MajorGain[company] = original.MajorGain[company];
                copy.SessionGain[company] = original.SessionGain[company];
                copy.RealizedBonusGain[company] = original.RealizedBonusGain[company];
                copy.ShortReturn[company] = original.ShortReturn[company];
                copy.DailyQuantity[company] = (int[])original.DailyQuantity[company].Clone();
                copy.AugmentBuyDays[company] = new HashSet<int>(original.AugmentBuyDays[company]);
                copy.AugmentHeldDays[company] = original.AugmentHeldDays[company];
                copy.RealizedAugmentBonus[company] = original.RealizedAugmentBonus[company];
            }
            copy.AugmentSoldCompanies.UnionWith(original.AugmentSoldCompanies);
            copy.LongTermAppliedCompanies.UnionWith(original.LongTermAppliedCompanies);
            copy.SteadyBuyAppliedCompanies.UnionWith(original.SteadyBuyAppliedCompanies);
            copy.ShortLiquidatedCompanies.UnionWith(original.ShortLiquidatedCompanies);
            for (int i = 0; i < original.Slots.Length; i++) {
                copy.Slots[i].Claim = original.Slots[i].Claim; copy.Slots[i].Active = original.Slots[i].Active;
                copy.Slots[i].IsShort = original.Slots[i].IsShort;
                copy.Slots[i].Plan = Copy(original.Slots[i].Plan);
                copy.Slots[i].BoughtDay = original.Slots[i].BoughtDay; copy.Slots[i].EntryBps = original.Slots[i].EntryBps;
            }
            return copy;
        }
        private static Interval[] Copy(Interval[] values) => values.Select(i => new Interval { entryDay = i.entryDay, exitDay = i.exitDay }).ToArray();
        public Action CaptureDeveloperCheckpoint(string roomId)
        {
            int savedDay = ProcessedDay; bool savedLive = liveTrading, savedLocked = allLocked;
            var restore = new[] {
                DeveloperCheckpoint.Map(stockPlayers, CopyStockPlayer),
                DeveloperCheckpoint.Map(fills, values => new List<StockFill>(values)),
                DeveloperCheckpoint.Map(orders, Copy), DeveloperCheckpoint.Map(reservations, Copy),
                DeveloperCheckpoint.Map(selected, values => new List<string>(values)),
                DeveloperCheckpoint.Map(assets, value => value), DeveloperCheckpoint.Map(turnStartAssets, value => value),
                DeveloperCheckpoint.Map(costs, value => value), DeveloperCheckpoint.Map(costRequests, value => value),
                DeveloperCheckpoint.Map(lastTurnReturn, value => value), DeveloperCheckpoint.Map(bestTurnReturn, value => value),
                DeveloperCheckpoint.Map(history, values => values.Select(v => new ReturnPoint { turn = v.turn, returnBps = v.returnBps }).ToList()),
                DeveloperCheckpoint.Map(settledBoards, CopyBoard),
                DeveloperCheckpoint.Map(settledPlayers, values => values.Select(p => new PlayerSettlement { playerId = p.playerId,
                    startingAssets = p.startingAssets, profit = p.profit, endingAssets = p.endingAssets, turnReturnBps = p.turnReturnBps,
                    baseProfit = p.baseProfit, augmentBonus = p.augmentBonus,
                    companyProfits = p.companyProfits.Select(c => new CompanyProfit { companyId = c.companyId, allocatedAssets = c.allocatedAssets, profit = c.profit, baseProfit = c.baseProfit, augmentBonus = c.augmentBonus, returnBps = c.returnBps }).ToList() }).ToArray()),
                DeveloperCheckpoint.Map(stockReturns, values => values.ToDictionary(p => p.Key, p => p.Value.ToDictionary(c => c.Key, c => c.Value))),
                DeveloperCheckpoint.Map(stockHistory, values => values.ToDictionary(p => p.Key, p => p.Value.ToDictionary(c => c.Key, c => c.Value))),
                DeveloperCheckpoint.Map(stockShortHistory, values => values.ToDictionary(p => p.Key, p => p.Value.ToDictionary(c => c.Key, c => c.Value))),
                CaptureDrawState(), // [실험] 그리기 턴
                CaptureLeverageState() // [실험] 풀베팅
            };
            return () => { foreach (var action in restore) action(); ProcessedDay = savedDay; liveTrading = savedLive; allLocked = savedLocked; };
        }
        public bool StockEnabled { get; private set; }
        public static MarketService CreateStockSystem(int seed, StockPatternLibrary library = null)
        {
            var rules = new InvestmentRules { initialAssets = StockRules.InitialAssets, comebackGrant = StockRules.InitialAssets / 10, entryAtOpen = true, minHoldingDays = 1, maxHoldingDays = 30, maxIntervalsPerCompany = 0 };
            var frozenLibrary = (library ?? StockPatternLibrary.CreateDefault()).Copy();
            return new MarketService(t => GenerateStockMarket(seed, t, frozenLibrary), rules) { StockEnabled = true, stockSeed = seed, UsesWindowInformation = true };
        }
        // Pattern-only markets have no additional BIO outcome event.
        public static int BioSuccessChance(int seed, int turn) => 0;
        private static MarketData GenerateStockMarket(int seed, int turn, StockPatternLibrary library)
            => PatternMarketGenerator.Generate(seed, turn, library: library);
        private Dictionary<string, int> StockHoldings(string player)
            => stockPlayers.TryGetValue(player, out var p) ? p.Shares : new Dictionary<string, int>();
        private bool HasStockAugment(string player, string id) => stockPlayers[player].Augments.Contains(id);
        private void BeginStockTurn()
        {
            ProcessedDay = 0;
            liveTrading = false;
            ClearSwap(); // 교환 턴이면 GameRoom이 턴 시작 직후 다시 설정한다.
            ClearDrawing(); // [실험] 그리기 턴이면 GameRoom이 턴 시작 직후 다시 연다.
            foreach (var history in fills.Values) history.Clear();
            foreach (string id in players)
            {
                if (!stockPlayers.TryGetValue(id, out var p)) stockPlayers.Add(id, p = new StockPlayer());
                p.Discount = 0; p.PendingDiscount = 0;
                // The previous turn's profit is already in assets/history. Each new turn
                // starts with all thirty slots in BANK and every company supply unclaimed.
                foreach (var slot in p.Slots) { slot.Claim = null; slot.Active = false; slot.IsShort = false; slot.BoughtDay = -1; slot.EntryBps = 0; slot.Plan = Array.Empty<Interval>(); }
                foreach (string company in InvestmentRules.CompanyIds) {
                    p.Shares[company] = 0;
                    Array.Clear(p.DailyQuantity[company], 0, 31); p.Gain[company] = 0; p.HiddenGain[company] = 0;
                    p.MajorGain[company] = 0; p.SessionGain[company] = 0; p.RealizedBonusGain[company] = 0; p.ShortReturn[company] = 0;
                    p.AugmentBuyDays[company].Clear(); p.AugmentHeldDays[company] = 0;
                    p.RealizedAugmentBonus[company] = 0;
                }
                p.AugmentSoldCompanies.Clear();
                p.LongTermAppliedCompanies.Clear();
                p.SteadyBuyAppliedCompanies.Clear();
                p.ShortLiquidatedCompanies.Clear();
                p.DiversifyDays = 0;
                p.BankPlan = Array.Empty<Interval>();
                p.DraftSharesRemaining = StockRules.SharesPerPick;
                p.Chosen = true; p.Candidates = new string[0];
                p.CandidateDeck = Array.Empty<string>(); p.CandidateRerolled = Array.Empty<bool>();
                p.EnteredDownturns.Clear(); p.ConvertedDownturns.Clear();
                // 증강은 고른 턴에만 적용: 새 턴이 시작되면 지난 턴 증강은 사라진다(교환 턴은 증강 없이 진행).
                ClearAugment(p, id);
            }
        }
        public CompanyShareState[] GetShareMarket()
            => InvestmentRules.CompanyIds.Select(id => new CompanyShareState { companyId = id,
                totalShares = id == "BANK" ? StockRules.BankSupply : StockRules.Supply,
                fills = fills[id].ToArray(), owners = players.Select(player => PublicOwner(id, player)).ToArray() }).ToArray();

        /// <summary>
        /// Calculates the current mark-to-market value without settling the turn.
        /// Every slot represents one equal fraction of the turn-start assets, matching
        /// the settlement formula. Information purchases are coins and intentionally
        /// do not reduce this value.
        /// </summary>
        public LiveAssetRow[] GetLiveAssets()
            => players.Select(player => {
                long current = EstimateStockAssets(player), start = turnStartAssets.TryGetValue(player, out var value) ? value : 0;
                return new LiveAssetRow { playerId = player, totalAssets = current, startingAssets = start, turnReturnBps = Settlement.ReturnBps(start, current) };
            }).ToArray();
        private ShareOwner PublicOwner(string company, string player)
        {
            var p = stockPlayers[player];
            if (!liveTrading && (ProcessedDay > 0 || p.Shares.Values.Any(q => q > 0)))
            {
                if (company == "BANK") return new ShareOwner { playerId = player, shares = BankSlots(p) };
                int invested = p.Slots.Count(slot => slot.Claim == company && Invested(slot, ProcessedDay));
                return new ShareOwner { playerId = player, shares = invested, reserved = p.Shares[company] - invested };
            }
            return new ShareOwner { playerId = player, shares = p.Shares[company] };
        }
        private bool Invested(Slot slot, int day) => slot.Claim != null && (slot.Plan.Length == 0 ||
            slot.Plan.Any(i => i.entryDay <= day && day <= i.exitDay));
        private int BankSlots(StockPlayer p) => p.Slots.Count(slot => !Invested(slot, ProcessedDay));
        private static int ActiveShares(StockPlayer p, string company) =>
            p.Slots.Where(s => s.Active && (s.Claim ?? "BANK") == company).Sum(s => s.IsShort ? -1 : 1);

        private IEnumerable<string> SteadyBuyEligibleCompanies(string player)
        {
            var p = stockPlayers[player];
            int remaining = Math.Max(0, StockRules.SteadyBuyMaxCompanies - p.SteadyBuyAppliedCompanies.Count);
            var activeExtra = InvestmentRules.CompanyIds
                .Where(c => p.Shares[c] > 0 && !p.SteadyBuyAppliedCompanies.Contains(c))
                .OrderByDescending(c => {
                    bool met = p.AugmentHeldDays[c] >= StockRules.SteadyBuyMinHeldDays && p.AugmentBuyDays[c].Count >= StockRules.SteadyBuyMinDays;
                    return met ? (p.SessionGain[c] > 0m ? 2 : 1) : 0;
                })
                .ThenByDescending(c => p.SessionGain[c])
                .ThenByDescending(c => p.Shares[c])
                .ThenByDescending(c => p.AugmentHeldDays[c])
                .ThenBy(c => c)
                .Take(remaining);
            return p.SteadyBuyAppliedCompanies.Concat(activeExtra);
        }

        private bool SteadyBuyReady(string player, string company)
        {
            var p = stockPlayers[player];
            return p.Augments.Contains("STEADY_BUY")
                && p.Shares[company] > 0
                && p.AugmentHeldDays[company] >= StockRules.SteadyBuyMinHeldDays
                && p.AugmentBuyDays[company].Count >= StockRules.SteadyBuyMinDays
                && SteadyBuyEligibleCompanies(player).Contains(company);
        }

        private IEnumerable<string> HoldToEndEligibleCompanies(string player)
        {
            var p = stockPlayers[player];
            return InvestmentRules.CompanyIds
                .Where(c => p.Shares[c] > 0)
                .OrderByDescending(c => {
                    if (p.AugmentSoldCompanies.Contains(c)) return 0;
                    if (p.AugmentHeldDays[c] < StockRules.HoldToEndMinHeldDays) return 1;
                    return p.SessionGain[c] > 0m ? 3 : 2;
                })
                .ThenByDescending(c => p.SessionGain[c])
                .ThenByDescending(c => p.Shares[c])
                .ThenByDescending(c => p.AugmentHeldDays[c])
                .ThenBy(c => c)
                .Take(StockRules.HoldToEndMaxCompanies);
        }

        private bool HoldToEndReady(string player, string company)
        {
            var p = stockPlayers[player];
            return p.Augments.Contains("HOLD_TO_END")
                && p.Shares[company] > 0
                && p.AugmentHeldDays[company] >= StockRules.HoldToEndMinHeldDays
                && ProcessedDay >= 30
                && !p.AugmentSoldCompanies.Contains(company)
                && HoldToEndEligibleCompanies(player).Contains(company);
        }

        private IEnumerable<string> LongTermEligibleCompanies(string player)
        {
            var p = stockPlayers[player];
            int remaining = Math.Max(0, StockRules.LongTermMaxCompanies - p.LongTermAppliedCompanies.Count);
            var activeExtra = InvestmentRules.CompanyIds
                .Where(c => p.Shares[c] > 0 && !p.LongTermAppliedCompanies.Contains(c))
                .OrderByDescending(c => p.AugmentHeldDays[c] >= 10 ? (p.SessionGain[c] > 0m ? 2 : 1) : 0)
                .ThenByDescending(c => p.SessionGain[c])
                .ThenByDescending(c => p.Shares[c])
                .ThenByDescending(c => p.AugmentHeldDays[c])
                .ThenBy(c => c)
                .Take(remaining);
            return p.LongTermAppliedCompanies.Concat(activeExtra);
        }

        private bool LongTermReady(string player, string company)
        {
            var p = stockPlayers[player];
            return p.Augments.Contains("LONG_TERM")
                && p.Shares[company] > 0 && p.AugmentHeldDays[company] >= 10
                && LongTermEligibleCompanies(player).Contains(company);
        }

        private bool MajorShareholderReady(StockPlayer p, string company)
            => p.Augments.Contains("MAJOR_SHAREHOLDER") && p.Shares[company] > StockRules.PersonalLimit;

        private decimal CurrentSessionExtraGain(string player, string company)
        {
            var p = stockPlayers[player];
            decimal sGain = p.SessionGain[company];
            if (sGain == 0m) return 0m;
            bool shortActive = p.Augments.Contains("DOWNTURN_EXPLORER") && p.Shares[company] < 0;
            if (sGain < 0m)
                return shortActive ? sGain * (StockRules.DownturnMultiplierPct / 100m - 1m) : 0m;
            decimal mult = 1m;
            if (LongTermReady(player, company)) mult *= 2m;
            if (SteadyBuyReady(player, company)) mult *= 3m;
            if (HoldToEndReady(player, company)) mult *= 4m;
            if (shortActive) mult *= StockRules.DownturnMultiplierPct / 100m;
            return sGain * (mult - 1m);
        }

        private static decimal MajorShareholderExtraGain(StockPlayer p, string company)
        {
            if (!p.Augments.Contains("MAJOR_SHAREHOLDER")) return 0m;
            decimal mg = p.MajorGain[company];
            return mg > 0m ? mg * (StockRules.MajorExcessMultiplier - 1) : 0m;
        }

        private static decimal DiversifyExtraGain(StockPlayer p, string company, decimal clampedRawGain)
        {
            if (!p.Augments.Contains("DIVERSIFY")) return 0m;
            if (clampedRawGain < 0m) return -clampedRawGain * 0.4m;
            int bonusPct = StockRules.DiversifyBonusPercent(p.DiversifyDays);
            return clampedRawGain > 0m && bonusPct > 0 ? clampedRawGain * bonusPct / 100m : 0m;
        }

        private decimal TotalCompanyGain(string player, string company, int maxQty, out decimal clampedRawGain)
        {
            var p = stockPlayers[player];
            clampedRawGain = Math.Max(-maxQty, p.Gain[company]);
            decimal augmentExtra = HiddenLossControlDelta(p, company)
                + DiversifyExtraGain(p, company, clampedRawGain)
                + MajorShareholderExtraGain(p, company)
                + p.RealizedBonusGain[company]
                + CurrentSessionExtraGain(player, company);
            decimal afterAugment = Math.Max(-maxQty, clampedRawGain + augmentExtra);
            decimal leverageExtra = CappedLeverageExtra(player, company, maxQty, afterAugment);
            return afterAugment + leverageExtra;
        }

        private PortfolioHolding BuildHolding(string player, StockPlayer p, string company)
        {
            int heldDays = p.AugmentHeldDays[company];
            int totalHeldDays = p.DailyQuantity[company].Skip(1).Count(q => q > 0);
            int buyDays = p.AugmentBuyDays[company].Count;
            bool steadyReady = SteadyBuyReady(player, company);
            bool holdReady = HoldToEndReady(player, company);
            bool longTermReady = LongTermReady(player, company);
            bool majorReady = MajorShareholderReady(p, company);
            bool majorBanked = MajorShareholderExtraGain(p, company) > 0m;
            bool soldInTurn = p.AugmentSoldCompanies.Contains(company);
            bool shortLiquidated = p.ShortLiquidatedCompanies.Contains(company);
            int shortReturnBps = (int)Math.Round(p.ShortReturn[company] * 10000m);
            long bonus = EstimateAugmentBonus(player, company);
            var entry = AverageEntry(p, company);
            int maxQty = p.DailyQuantity[company].Max();
            int liveReturnBps = 0;
            long liveProfit = 0;
            if (maxQty > 0 && turnStartAssets.TryGetValue(player, out var investable))
            {
                decimal totalGain = TotalCompanyGain(player, company, maxQty, out _);
                liveReturnBps = (int)Math.Round(10000m * totalGain / maxQty);
                liveProfit = (long)Math.Round(investable * totalGain / StockRules.Slots, MidpointRounding.AwayFromZero);
            }
            return new PortfolioHolding { averageEntryBps = entry.average, entryDay = entry.firstDay, companyId = company, shares = p.Shares[company], activeShares = ActiveShares(p, company),
                consecutiveTurns = p.Streak[company], buyDays = buyDays, heldDays = heldDays, totalHeldDays = totalHeldDays, shortReturnBps = shortReturnBps,
                steadyBuyReady = steadyReady, holdToEndReady = holdReady, longTermReady = longTermReady, majorShareholderReady = majorReady, majorShareholderBanked = majorBanked, soldInTurn = soldInTurn, shortLiquidated = shortLiquidated,
                estimatedAugmentBonus = bonus, liveReturnBps = liveReturnBps, liveProfit = liveProfit };
        }

        public void BeginLiveTrading() { liveTrading = true; }
        public RuleResult SetPosition(RequestContext context, ShareOrder order)
        {
            string error = CheckContext(context, Protocol.Investment);
            if (error != "") return new RuleResult(error);
            if (!liveTrading || allLocked || ProcessedDay >= 30) return new RuleResult("ORDER_LOCKED");
            var p = stockPlayers[context.PlayerId];
            if (order?.companyId == null || !p.Shares.ContainsKey(order.companyId)) return new RuleResult("INVALID_COMPANY");
            string company = order.companyId;
            int current = p.Shares[company];
            int target = order.targetShares;
            bool shortOnly = StockRules.CanShort(p.Augments.ToArray(), company);
            int cap = StockRules.ShareLimit(p.Augments.ToArray(), company);
            int minTarget = shortOnly ? -cap : 0;
            int maxTarget = shortOnly ? 0 : cap;
            if (target < minTarget || target > maxTarget) return new RuleResult("SHARE_LIMIT");
            if (target < 0 && p.ShortLiquidatedCompanies.Contains(company)) return new RuleResult("SHORT_LIQUIDATED");
            int delta = target - current;
            if (delta == 0) return new RuleResult();
            int slotDelta = Math.Abs(target) - Math.Abs(current);
            if (slotDelta > StockRules.Slots - p.Shares.Values.Sum(q => Math.Abs(q))) return new RuleResult("PORTFOLIO_FULL");
            int supply = company == "BANK" ? StockRules.BankSupply : StockRules.Supply;
            if (slotDelta > supply - stockPlayers.Values.Sum(owner => Math.Abs(owner.Shares[company])))
            {
                if (p.Augments.Contains("OPPORTUNITY") && p.OpportunityTurn != turn) {
                    p.OpportunityTurn = turn; p.Discount = Math.Min(4, p.Discount + 2); p.PendingDiscount = 2;
                }
                return new RuleResult("INSUFFICIENT_SHARES");
            }
            bool sideChanged = current != 0 && target != 0 && Math.Sign(current) != Math.Sign(target);
            if (target == 0 || sideChanged)
                RealizeAugmentBonus(p, context.PlayerId, company);
            int kept = sideChanged ? 0 : Math.Min(Math.Abs(current), Math.Abs(target));
            foreach (var slot in p.Slots.Where(s => s.Claim == company).Skip(kept).ToList()) {
                slot.Active = false;
                slot.Claim = null;
                slot.IsShort = false;
                slot.BoughtDay = -1;
                slot.EntryBps = 0;
            }
            foreach (var slot in p.Slots.Where(s => s.Claim == null).Take(Math.Abs(target) - kept).ToList()) {
                slot.Active = true;
                slot.Claim = company;
                slot.IsShort = target < 0;
                slot.BoughtDay = ProcessedDay;
                slot.EntryBps = market.ChangeBps(company, ProcessedDay);
            }
            p.Shares[company] = target;
            if (current > 0 && target < current) p.AugmentSoldCompanies.Add(company);
            if (target > 0 && target > Math.Max(0, current)) p.AugmentBuyDays[company].Add(ProcessedDay);
            if (target <= 0) p.Streak[company] = 0;
            if (target == 0 || sideChanged) ResetAugmentHoldingSession(p, company);
            fills[company].Add(new StockFill { playerId = context.PlayerId, day = ProcessedDay, quantity = delta });
            return new RuleResult();
        }
        public PortfolioState GetPortfolio(string playerId)
        {
            if (!stockPlayers.TryGetValue(playerId, out var p)) return new PortfolioState { holdings = new PortfolioHolding[0], augments = new string[0], candidates = new string[0], insights = new StockInsight[0] };
            var state = new PortfolioState { processedDay = ProcessedDay, usedSlots = p.Shares.Values.Sum(q => Math.Abs(q)), informationDiscount = p.Discount, augmentChosen = p.Chosen,
                draftSharesRemaining = p.DraftSharesRemaining,
                priorityUsed = p.PriorityUsed, concentrationCompany = p.Focus, augments = p.Augments.ToArray(), candidates = (string[])p.Candidates.Clone(),
                candidateRerolled = (bool[])p.CandidateRerolled.Clone(), augmentRerollsExhausted = p.CandidateDeck.Length == 0, downturnEntries = p.DownturnEntries, diversifyDays = p.DiversifyDays,
                realizedAugmentBonus = p.RealizedAugmentBonus.Values.Sum(),
                holdings = p.Shares.Select(v => BuildHolding(playerId, p, v.Key)).ToArray(),
                insights = Array.Empty<StockInsight>() };
            DecorateLeveragePortfolio(playerId, state); // [실험] 풀베팅
            return state;
        }
        public RuleResult TradeShares(RequestContext c, ShareOrder[] requested)
        {
            string error = CheckContext(c, Protocol.Selection); if (error != "") return new RuleResult(error);
            if (allLocked) return new RuleResult("ORDER_LOCKED");
            var p = stockPlayers[c.PlayerId];
            if (requested == null || requested.Length == 0 || requested.Length > InvestmentRules.CompanyIds.Length - 1 || requested.Any(v => v == null)) return new RuleResult("INVALID_SHARE_ORDER");
            if (requested.Select(v => v.companyId).Distinct().Count() != requested.Length) return new RuleResult("DUPLICATE_COMPANY");
            var candidate = new Dictionary<string, int>(p.Shares);
            foreach (var v in requested)
            {
                if (v.companyId == "BANK") return new RuleResult("AUTOMATIC_BANK");
                if (v.companyId == null || !candidate.ContainsKey(v.companyId)) return new RuleResult("INVALID_COMPANY");
                int cap = StockRules.ShareLimit(p.Augments.ToArray(), v.companyId);
                if (v.targetShares < 0 || v.targetShares > cap) return new RuleResult("SHARE_LIMIT");
                candidate[v.companyId] = v.targetShares;
            }
            if (candidate.Values.Sum() > StockRules.Slots) return new RuleResult("PORTFOLIO_FULL");
            int purchased = requested.Sum(v => Math.Max(0, v.targetShares - p.Shares[v.companyId]));
            if (purchased > p.DraftSharesRemaining) return new RuleResult("DRAFT_SHARE_LIMIT");
            var plans = GetReservations(c.PlayerId);
            foreach (var v in requested)
            {
                var ranges = plans.FirstOrDefault(i => i.companyId == v.companyId)?.intervals;
                if (v.targetShares > 0 && ranges?.Length > 0 && ranges.All(i => i.exitDay <= ProcessedDay))
                    return new RuleResult("INVALID_DAY");
            }
            foreach (var v in requested)
                if (players.Where(id => id != c.PlayerId).Sum(id => stockPlayers[id].Shares[v.companyId]) + v.targetShares > StockRules.Supply)
                {
                    if (p.Augments.Contains("OPPORTUNITY") && p.OpportunityTurn != turn)
                    { p.OpportunityTurn = turn; p.Discount = Math.Min(4, p.Discount + 2); p.PendingDiscount = 2; }
                    return new RuleResult("INSUFFICIENT_SHARES");
                }
            foreach (var v in requested)
            {
                foreach (var slot in p.Slots.Where(x => x.Claim == v.companyId).Skip(v.targetShares))
                { slot.Claim = null; slot.Plan = Array.Empty<Interval>(); }
            }
            foreach (var v in requested)
            {
                int previousShares = p.Shares[v.companyId];
                int existing = p.Slots.Count(x => x.Claim == v.companyId);
                foreach (var slot in p.Slots.Where(x => x.Claim == null).Take(v.targetShares - existing))
                    slot.Claim = v.companyId;
                var plan = plans.FirstOrDefault(i => i.companyId == v.companyId)?.intervals ?? Array.Empty<Interval>();
                foreach (var slot in p.Slots.Where(x => x.Claim == v.companyId)) slot.Plan = plan;
                if (v.targetShares == 0) RealizeAugmentBonus(p, c.PlayerId, v.companyId);
                p.Shares[v.companyId] = v.targetShares;
                if (v.targetShares > previousShares)
                {
                    p.AugmentBuyDays[v.companyId].Add(ProcessedDay);
                    fills[v.companyId].Add(new StockFill { playerId = c.PlayerId, day = ProcessedDay, quantity = v.targetShares - previousShares });
                }
                if (v.targetShares < previousShares) p.AugmentSoldCompanies.Add(v.companyId);
                if (v.targetShares == 0) { p.Streak[v.companyId] = 0; ResetAugmentHoldingSession(p, v.companyId); }
            }
            p.DraftSharesRemaining -= purchased;
            return new RuleResult();
        }
        private static void ResetAugmentHoldingSession(StockPlayer p, string company)
        {
            p.AugmentBuyDays[company].Clear();
            p.AugmentHeldDays[company] = 0;
            p.AugmentSoldCompanies.Remove(company);
            p.SessionGain[company] = 0m;
            p.ShortReturn[company] = 0m;
        }
        private void RealizeAugmentBonus(StockPlayer p, string player, string company)
        {
            bool longTermApplied = LongTermReady(player, company);
            bool steadyBuyApplied = SteadyBuyReady(player, company);
            decimal extra = CurrentSessionExtraGain(player, company);
            if (extra == 0m) return;
            if (longTermApplied && extra > 0m) p.LongTermAppliedCompanies.Add(company);
            if (steadyBuyApplied && extra > 0m) p.SteadyBuyAppliedCompanies.Add(company);
            p.RealizedBonusGain[company] += extra;
            if (turnStartAssets.TryGetValue(player, out var investable))
                p.RealizedAugmentBonus[company] = (long)Math.Round(investable * p.RealizedBonusGain[company] / StockRules.Slots, MidpointRounding.AwayFromZero);
        }
        public void BeginDraftPick(string playerId) => stockPlayers[playerId].DraftSharesRemaining = StockRules.SharesPerPick;
        public void BeginAugmentSelection()
        {
            foreach (var id in players)
            {
                var p = stockPlayers[id];
                var random = new Random(unchecked(stockSeed ^ turn * 7919 ^ Array.IndexOf(players, id) * 397));
                // 지금 가진 증강과 예전에 고른 증강은 후보에서 뺀다. (다 써버린 경우에만 지금 것 빼고 전부 다시 허용)
                var available = StockRules.Augments.Where(a => !p.Augments.Contains(a) && !p.PastAugments.Contains(a)).ToList();
                if (available.Count == 0) available = StockRules.Augments.Where(a => !p.Augments.Contains(a)).ToList();
                var shuffled = available.OrderBy(a => random.Next()).ToArray();
                p.Candidates = shuffled.Take(3).ToArray();
                if (LeverageRules.Preview && turn == 1) // [실험] 녹화용: 풀베팅을 맨 앞 후보로(시간 초과 자동 선택도 이것)
                    p.Candidates = new[] { LeverageRules.Id }.Concat(p.Candidates.Where(c => c != LeverageRules.Id)).Take(3).ToArray();
                p.CandidateDeck = shuffled.Where(a => !p.Candidates.Contains(a)).ToArray();
                p.CandidateRerolled = new bool[p.Candidates.Length];
                p.Chosen = false;
            }
        }
        public RuleResult ChooseAugment(RequestContext c, string id, string company)
        {
            string error = CheckContext(c, StockRules.AugmentPhase); if (error != "") return new RuleResult(error);
            var p = stockPlayers[c.PlayerId];
            if (p.Chosen) return new RuleResult("AUGMENT_ALREADY_CHOSEN");
            if (id == null || !p.Candidates.Contains(id)) return new RuleResult("INVALID_AUGMENT");
            ClearAugment(p, c.PlayerId);
            p.Augments.Add(id); p.Chosen = true;
            if (!p.PastAugments.Contains(id)) p.PastAugments.Add(id);
            return new RuleResult();
        }
        /// <summary>증강은 고른 그 턴에만 쓴다. 턴이 시작되면(그리고 새로 고를 때) 이전 증강과 그 진행 상태를 모두 지운다.</summary>
        private void ClearAugment(StockPlayer p, string playerId)
        {
            p.Augments.Clear();
            p.DownturnEntries = 0; p.DiversifyDays = 0; p.EnteredDownturns.Clear(); p.ConvertedDownturns.Clear();
            ResetLeverage(playerId);
            p.PriorityUsed = false; p.Focus = null; p.Discount = 0; p.PendingDiscount = 0;
            p.LongTermAppliedCompanies.Clear();
            p.SteadyBuyAppliedCompanies.Clear();
            p.ShortLiquidatedCompanies.Clear();
            foreach (string firm in InvestmentRules.CompanyIds) {
                ResetAugmentHoldingSession(p, firm); p.RealizedBonusGain[firm] = 0m; p.RealizedAugmentBonus[firm] = 0;
            }
        }
        public RuleResult RerollAugment(RequestContext c, string id)
        {
            string error = CheckContext(c, StockRules.AugmentPhase); if (error != "") return new RuleResult(error);
            var p = stockPlayers[c.PlayerId];
            if (p.Chosen) return new RuleResult("AUGMENT_ALREADY_CHOSEN");
            int slot = id == null ? -1 : Array.IndexOf(p.Candidates, id);
            if (slot < 0) return new RuleResult("INVALID_AUGMENT");
            if (p.CandidateRerolled[slot]) return new RuleResult("AUGMENT_ALREADY_REROLLED");
            if (p.CandidateDeck.Length == 0) return new RuleResult("NO_AUGMENT_CANDIDATES");
            p.Candidates[slot] = p.CandidateDeck[0];
            p.CandidateDeck = p.CandidateDeck.Skip(1).ToArray();
            p.CandidateRerolled[slot] = true;
            return new RuleResult();
        }
        public bool AllAugmentsChosen => players.All(id => stockPlayers[id].Chosen);
        public void CompleteAugmentSelection()
        {
            foreach (var id in players.Where(id => !stockPlayers[id].Chosen))
                ChooseAugment(new RequestContext("", turn, StockRules.AugmentPhase, id), stockPlayers[id].Candidates[0], "AI");
        }
        public RuleResult ConsumePriority(string playerId)
        {
            var p = stockPlayers[playerId];
            if (!p.Augments.Contains("PRIORITY") || p.PriorityUsed) return new RuleResult("PRIORITY_UNAVAILABLE");
            p.PriorityUsed = true; return new RuleResult();
        }
        public void SimulateDay()
        {
            if (ProcessedDay >= 30) return;
            int day = ++ProcessedDay;
            foreach (var entry in stockPlayers)
            {
                var p = entry.Value;
                bool leverageHeld = false; decimal leverageChange = 0; // [실험] 풀베팅
                var heldCompanies = new HashSet<string>();
                var dayCompanyGain = new Dictionary<string, decimal>();
                var dayShortUnitChange = new Dictionary<string, decimal>();
                foreach (var slot in p.Slots)
                {
                    // 실시간 투자 중 빈 슬롯은 현금 대기 상태다. 실제로 BANK를
                    // 선택한 슬롯만 BANK 수익을 받으며, 아무 주식도 없다고 해서
                    // 자동으로 예금 수익이 붙지 않도록 한다.
                    string company = liveTrading ? (slot.Active ? slot.Claim ?? "BANK" : null) : Invested(slot, day) ? slot.Claim : "BANK";
                    if (string.IsNullOrEmpty(company)) continue;
                    bool explicitHold = liveTrading || slot.Claim == company;
                    if (explicitHold) heldCompanies.Add(company);
                    // Outside the BANK reservation, idle slots remain cash without market returns.
                    if (!liveTrading && company == "BANK" && p.BankPlan.Length > 0 && !p.BankPlan.Any(i => i.entryDay <= day && day <= i.exitDay)) continue;
                    // Each slot represents a fixed share of the turn's starting capital.
                    // Sum chart percentage-point differences across held days, without price ratios or compounding.
                    // 실시간 매수는 이미 공개된 ProcessedDay 종가로 즉시 체결되므로, 다음 날부터 바로 등락이 반영된다.
                    decimal change = (market.ChangeBps(company, day) - market.ChangeBps(company, day - 1)) / 10000m;
                    // 하락장 탐색기 선물 매도(숏) 포지션: 하락 시 수익, 상승 시 손실
                    if (slot.IsShort && explicitHold)
                    {
                        change = -change;
                        dayShortUnitChange[company] = change;
                    }
                    p.Gain[company] += change;
                    if (explicitHold) p.SessionGain[company] += change;
                    if (day >= 26 && explicitHold) p.HiddenGain[company] += change;
                    if (explicitHold)
                    {
                        dayCompanyGain.TryGetValue(company, out var acc);
                        dayCompanyGain[company] = acc + change;
                    }
                    if (AddLeverageSlot(entry.Key, company, change)) { leverageHeld = true; leverageChange = change; }
                    p.DailyQuantity[company][day]++;
                    if (!liveTrading && slot.Claim != null && slot.Plan.Length > 0 && slot.Plan.Max(i => i.exitDay) == day)
                    {
                        if (Math.Abs(p.Shares[slot.Claim]) == 1)
                        {
                            // 예약 종료일도 보유 일수에 포함한 뒤 세션 보너스를 확정한다
                            if (p.Shares[slot.Claim] > 0) { p.AugmentHeldDays[slot.Claim]++; heldCompanies.Remove(slot.Claim); }
                            RealizeAugmentBonus(p, players.First(id => stockPlayers[id] == p), slot.Claim);
                        }
                        p.Shares[slot.Claim] += p.Shares[slot.Claim] > 0 ? -1 : 1;
                        if (p.Shares[slot.Claim] == 0)
                        {
                            p.Streak[slot.Claim] = 0;
                            ResetAugmentHoldingSession(p, slot.Claim);
                        }
                        slot.Claim = null;
                        slot.IsShort = false;
                        slot.Plan = Array.Empty<Interval>();
                    }
                }
                foreach (var kv in dayCompanyGain)
                {
                    int qty = p.DailyQuantity[kv.Key][day];
                    if (qty > StockRules.PersonalLimit)
                        p.MajorGain[kv.Key] += kv.Value * (qty - StockRules.PersonalLimit) / qty;
                }
                if (heldCompanies.Count(c => p.DailyQuantity[c][day] >= StockRules.DiversifyMinShares) >= StockRules.DiversifyMinCompanies)
                    p.DiversifyDays++;
                foreach (var company in heldCompanies)
                    if (p.Shares[company] >= 0) p.AugmentHeldDays[company]++;
                CloseShortLiquidationDay(entry.Key, p, day, dayShortUnitChange);
                CloseLeverageDay(entry.Key, p, day, leverageChange, leverageHeld);
            }
        }
        /// <summary>하락장 탐색기: 매도 보유 중 2.5배 누적 수익률이 -50%(주가 +20% 상승) 이하가 되면 손실을 확정하고 전량 강제 종료하며 해당 턴 재매도를 막는다.</summary>
        private void CloseShortLiquidationDay(string player, StockPlayer p, int day, Dictionary<string, decimal> dayShortUnitChange)
        {
            if (!p.Augments.Contains("DOWNTURN_EXPLORER")) return;
            decimal mult = StockRules.DownturnMultiplierPct / 100m;
            foreach (var kv in dayShortUnitChange)
            {
                string company = kv.Key;
                if (p.Shares[company] >= 0 || p.ShortLiquidatedCompanies.Contains(company)) continue;
                p.ShortReturn[company] += kv.Value * mult;
                if (p.ShortReturn[company] * 10000m > StockRules.DownturnLiquidationBps) continue;
                RealizeAugmentBonus(p, player, company);
                p.ShortLiquidatedCompanies.Add(company);
                int closed = Math.Abs(p.Shares[company]);
                foreach (var slot in p.Slots.Where(s => s.Claim == company))
                {
                    slot.Active = false;
                    slot.Claim = null;
                    slot.IsShort = false;
                    slot.BoughtDay = -1;
                    slot.EntryBps = 0;
                    slot.Plan = Array.Empty<Interval>();
                }
                p.Shares[company] = 0;
                p.Streak[company] = 0;
                ResetAugmentHoldingSession(p, company);
                if (closed > 0) fills[company].Add(new StockFill { playerId = player, day = day, quantity = closed });
            }
        }
        /// <summary>지금 들고 있는 주식들의 평균 매수가(평단가, 0일 대비 bps)와 그중 가장 이른 진입일.</summary>
        private (int average, int firstDay) AverageEntry(StockPlayer p, string company)
        {
            var held = p.Slots.Where(s => s.Active && s.Claim == company && s.BoughtDay >= 0).ToArray();
            if (held.Length == 0) return (0, 0);
            return ((int)Math.Round(held.Average(s => (double)s.EntryBps), MidpointRounding.AwayFromZero), held.Min(s => s.BoughtDay));
        }
        private static Interval[] HeldIntervals(int[] quantities)
        {
            var result = new List<Interval>();
            for (int day = 1; day <= 30; day++)
            {
                if (quantities[day] == 0) continue;
                int first = day;
                while (day < 30 && quantities[day + 1] > 0) day++;
                result.Add(new Interval { entryDay = first, exitDay = day });
            }
            return result.ToArray();
        }
        public void LockPortfolios()
        {
            if (allLocked) return;
            if (!liveTrading) foreach (var id in players) ApplyStockPlans(id);
            while (ProcessedDay < 30) SimulateDay();
            foreach (var id in players)
                orders[id] = stockPlayers[id].DailyQuantity.Where(v => v.Value.Max() > 0).Select(v => new Investment {
                    companyId = v.Key, weightBps = v.Value.Max() * 10000 / StockRules.Slots, intervals = HeldIntervals(v.Value) }).ToArray();
            stockReturns[turn] = players.ToDictionary(id => id, id => stockPlayers[id].Gain.ToDictionary(
                v => v.Key, v => {
                    var p = stockPlayers[id];
                    int maxQty = Math.Max(1, p.DailyQuantity[v.Key].Max());
                    decimal totalGain = TotalCompanyGain(id, v.Key, maxQty, out _);
                    return (int)Math.Round(10000m * totalGain / maxQty);
                }));
            stockHistory[turn] = players.ToDictionary(id => id, id => stockPlayers[id].DailyQuantity.ToDictionary(v => v.Key, v => v.Value.Max()));
            stockShortHistory[turn] = players.ToDictionary(id => id, id => InvestmentRules.CompanyIds.ToDictionary(c => c, c => StockRules.CanShort(stockPlayers[id].Augments.ToArray(), c)));
            allLocked = true;
        }
        private static decimal HiddenLossControlDelta(StockPlayer p, string company)
        {
            if (!p.Augments.Contains("HIDDEN_LOSS_CONTROL")) return 0m;
            decimal hidden = p.HiddenGain[company];
            if (hidden == 0m) return 0m;
            return hidden < 0m ? -hidden * 0.5m : hidden;
        }
        private Investment[] BuildStockInvestments(string playerId)
        {
            var plans = GetReservations(playerId);
            return StockHoldings(playerId).Where(v => v.Value > 0 && v.Key != "BANK").Select(v => new Investment {
                companyId = v.Key,
                intervals = plans.FirstOrDefault(i => i.companyId == v.Key)?.intervals is Interval[] ranges && ranges.Length > 0
                    ? ranges : Array.Empty<Interval>()
            }).Concat(plans.Where(i => i.companyId == "BANK")).ToArray();
        }
        private void ApplyStockPlans(string playerId)
        {
            var plans = BuildStockInvestments(playerId);
            stockPlayers[playerId].BankPlan = plans.FirstOrDefault(i => i.companyId == "BANK")?.intervals ?? Array.Empty<Interval>();
            foreach (var slot in stockPlayers[playerId].Slots.Where(s => s.Claim != null))
                slot.Plan = plans.Single(i => i.companyId == slot.Claim).intervals;
        }
        private readonly Dictionary<int, Dictionary<string, Dictionary<string, int>>> stockReturns = new Dictionary<int, Dictionary<string, Dictionary<string, int>>>();
        private readonly Dictionary<int, Dictionary<string, Dictionary<string, bool>>> stockShortHistory = new Dictionary<int, Dictionary<string, Dictionary<string, bool>>>();
        private int StockHistoryRate(string player, string company, int requestedTurn) => stockReturns[requestedTurn][player][company];
        private int StockSharesForHistory(string player, string company, int requestedTurn)
            => stockHistory.TryGetValue(requestedTurn, out var snapshot) ? snapshot[player][company] : stockPlayers[player].Shares[company];
        private bool StockWasShort(string player, string company, int requestedTurn)
            => stockShortHistory.TryGetValue(requestedTurn, out var snapshot) && snapshot.TryGetValue(player, out var byCompany) && byCompany.TryGetValue(company, out var isShort)
                ? isShort
                : stockPlayers.TryGetValue(player, out var p) && StockRules.CanShort(p.Augments.ToArray(), company);
        private long EstimateAugmentBonus(string player, string company)
        {
            if (!turnStartAssets.TryGetValue(player, out var investable)) return 0;
            var p = stockPlayers[player];
            int maxQty = p.DailyQuantity[company].Max();
            if (maxQty <= 0) return 0;
            decimal totalGain = TotalCompanyGain(player, company, maxQty, out decimal clampedRawGain);
            decimal unrealizedExtra = totalGain - clampedRawGain - p.RealizedBonusGain[company];
            return unrealizedExtra == 0m ? 0L : (long)Math.Round(investable * unrealizedExtra / StockRules.Slots, MidpointRounding.AwayFromZero);
        }
        private long EstimateStockAssets(string player)
        {
            long investable = turnStartAssets.TryGetValue(player, out var start) ? start : 0;
            long profit = 0;
            var p = stockPlayers[player];
            foreach (var v in p.DailyQuantity.Where(v => v.Value.Max() > 0))
            {
                int maxQty = v.Value.Max();
                decimal totalGain = TotalCompanyGain(player, v.Key, maxQty, out _);
                profit += (long)Math.Round(investable * totalGain / StockRules.Slots, MidpointRounding.AwayFromZero);
            }
            return Math.Max(0, investable + profit);
        }
        private PlayerSettlement SettleStockPlayer(string player)
        {
            // Stock-mode information is paid with coins, not investment assets.
            long investable = turnStartAssets[player], profit = 0;
            var p = stockPlayers[player];
            var result = new PlayerSettlement { playerId = player, startingAssets = turnStartAssets[player] };
            foreach (var v in p.DailyQuantity.Where(v => v.Value.Max() > 0))
            {
                int maxQty = v.Value.Max();
                long allocated = investable * maxQty / StockRules.Slots;
                decimal totalGain = TotalCompanyGain(player, v.Key, maxQty, out decimal clampedRawGain);
                long baseAmount = (long)Math.Round(investable * clampedRawGain / StockRules.Slots, MidpointRounding.AwayFromZero);
                long amount = (long)Math.Round(investable * totalGain / StockRules.Slots, MidpointRounding.AwayFromZero);
                long bonus = amount - baseAmount;
                int rate = (int)Math.Round(10000m * totalGain / maxQty);
                result.baseProfit += baseAmount; result.augmentBonus += bonus;
                result.companyProfits.Add(new CompanyProfit { companyId = v.Key, allocatedAssets = allocated, profit = amount, baseProfit = baseAmount, augmentBonus = bonus, returnBps = rate });
                profit += amount;
            }
            result.endingAssets = Math.Max(0, investable + profit); result.profit = result.endingAssets - result.startingAssets;
            result.turnReturnBps = Settlement.ReturnBps(result.startingAssets, result.endingAssets);
            return result;
        }
        public int InformationDiscount(string playerId) => stockPlayers.TryGetValue(playerId, out var p) ? p.Discount : 0;
        public void ConsumeInformationDiscount(string playerId, int days) => stockPlayers[playerId].Discount -= days;
        public VisibleInformationWindow[] AnalysisWindows(string playerId)
        {
            if (turn <= 1 || !stockPlayers.TryGetValue(playerId, out var p)) return new VisibleInformationWindow[0];
            var previous = markets[turn - 1];
            return InvestmentRules.CompanyIds.Where(id =>
                p.Augments.Contains("TREND") && Enumerable.Range(28, 3).All(d => previous.ChangeBps(id, d) > previous.ChangeBps(id, d - 1)))
                .Select(id => new VisibleInformationWindow { companyId = id, recordId = "augment-" + turn + "-" + playerId + "-" + id, source = "AUGMENT", startDay = 1,
                    dailyChangesBps = GetWindow(turn, id, 1, 3), dailyOpenBps = GetOpenWindow(turn, id, 1, 3) }).ToArray();
        }
    }
}
