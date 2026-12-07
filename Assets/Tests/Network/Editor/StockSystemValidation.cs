using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BlackWhale.Flow;
using BlackWhale.Rules;
using BlackWhale.Rules.Information;
using BlackWhale.Shared;
using BlackWhale.UI.State;

namespace BlackWhale.Tests
{
    public static class StockSystemValidation
    {
        private static void Check(bool ok, string message) => RoomValidation.Check(ok, "STOCK-SYSTEM: " + message);
        private static readonly string[] Players = { "P1", "P2", "P3", "P4" };
        private sealed class Harness
        {
            public readonly TestClock Clock = new TestClock();
            public readonly MarketService Market = MarketService.CreateStockSystem(7741);
            public readonly SharedInformationService Info;
            public readonly GameRoom Room;
            private int sequence;
            public Harness(TimerMode mode = TimerMode.Realtime, LobbySettings lobbyOptions = null)
            {
                Info = new SharedInformationService(Market);
                Room = new GameRoom("STOCK", Market, Info, Clock, mode: mode, fixedOrderForFixture: true,
                    settings: new GameSettings(5, 6, 2, enableProgressionFeatures: false));
                for (int i = 1; i <= 4; i++) Room.Join("c" + i, "Player " + i);
                if (lobbyOptions != null) Check(Send(1, "SET_LOBBY_SETTINGS", new CommandPayload { lobbySettings = lobbyOptions }).success, "host configures lobby");
                for (int i = 1; i <= 4; i++) Send(i, "SET_READY", new CommandPayload { ready = true });
                Send(1, "START_GAME");
            }
            public CommandResult Send(int player, string type, CommandPayload payload = null)
                => Room.ProcessCommand("c" + player, new Command { type = type, turn = Room.Snapshot().turn, requestId = "s" + (++sequence), developerRevision = Room.Snapshot().developerRevision, payload = payload });
            public void FinishInfo()
            {
                FinishPublic();
                for (int player = 1; player <= 4; player++)
                {
                    Check(Room.Snapshot().phase == Protocol.Info, "information stays open until everyone finishes");
                    Check(Send(player, "COMPLETE_PHASE").success, "finish information");
                }
                Check(Room.Snapshot().phase == Protocol.Investment, "four completions start trading immediately");
            }
            public void FinishPublic()
            {
                while (Room.Snapshot().publicSelectionActive)
                {
                    var s = Room.Snapshot(); int p = int.Parse(s.publicSelectionPlayerId.Substring(1));
                    Check(Send(p, "REVEAL_INFORMATION_WINDOW", new CommandPayload { companyId = UiCompany(s.publicSelectionIndex), startDay = 1 }).success, "public pick");
                }
            }
            private string UiCompany(int index) => new[] { "AI", "BANK", "FOOD", "AUTO" }[index];
            public void Choose()
            {
                foreach (var id in Players)
                {
                    var p = Market.GetPortfolio(id);
                    Check(Send(int.Parse(id.Substring(1)), StockRules.Choose, new CommandPayload { augmentId = p.candidates[0], companyId = "AI" }).success, "choose own candidate");
                }
            }
            public CommandResult Trade(int player, string company, int shares) => Send(player, StockRules.Position,
                new CommandPayload { shareOrders = new[] { new ShareOrder { companyId = company, targetShares = shares } } });
            public void Deadline() { Clock.Seconds = Room.Snapshot().phase == Protocol.Selection ? Room.Snapshot().selectionDeadlineAtServerSeconds : Room.Snapshot().phaseEndsAtServerSeconds; Room.Tick(); }
        }
        public static string[] Run()
        {
            var names = new List<string>();
            Action<string, Action> run = (name, test) => { test(); names.Add("STOCK-SYSTEM/" + name); };
            run("intraday-position-changes-and-settlement", Draft);
            run("live-buys-fill-at-the-buy-day-close-and-report-average-entry", CloseFill);
            run("hidden-loss-control-day-boundaries-live-and-reserved-settlement", HiddenLossControl);
            run("percentage-point-settlement-at-zero-chart-price", PercentagePointSettlement);
            run("information-then-thirty-live-closes-and-market-reveal", Timeline);
            run("default-stock-information-phase-is-sixty-seconds", StockInformationMinute);
            run("private-reservations-live-supply-limits-public-fills", PickBudget);
            run("all-companies-random-public-private-purchase-replay-and-exhaustion", CompanyOnlyPublicPicks);
            run("configured-information-range-and-bank-visibility", ConfigurableLobby);
            run("configured-day-duration-boundaries-pause-and-catch-up", ConfiguredDayTiming);
            run("new-turn-snapshots-clear-old-private-data-and-periodic-state-keeps-deadlines", TurnSnapshots);
            run("all-unused-slots-automatically-fill-one-hundred-twenty-bank-shares", Bank);
            run("slot-weighted-multicompany-cash-and-settlement-replay", Settlement);
            run("developer-manual-days-timer-checkpoints-and-settlement-rewind", DeveloperMode);
            run("bank-reservations-limit-interest-and-idle-slots-return-to-cash", BankIntervals);
            run("classified-augment-candidates-and-choice-request-replay", Augments);
            run("individual-rerolls-six-distinct-candidates-replay-deadline-and-checkpoint", Rerolls);
            run("downturn-short-supply-checkpoint-and-settlement", DownturnExplorer);
            run("six-turns-augmentation-schedule-reset-timeouts-and-final-ranking", SixTurns);
            run("turn-start-restores-all-stock-supply-and-bank-preserving-assets-and-history", ResetHoldings);
            run("private-analysis-public-portfolio-copy-and-json-integers", Copies);
            run("classified-augment-effects-information-ledger-and-cumulative-holding-boundaries", Effects);
            run("host-lobby-kick-removes-player-frees-slot-and-preserves-reason", LobbyKick);
            return names.ToArray();
        }
        public static string[] RunAugments()
        {
            Augments(); Rerolls(); DownturnExplorer(); HiddenLossControl(); SixTurns(); Copies(); Effects();
            return new[] { "augment-candidates-and-request-replay", "individual-rerolls-and-checkpoints", "downturn-explorer-live-and-reserved-settlement",
                "hidden-loss-control-boundaries", "six-turn-augment-replacement-and-timeouts", "portfolio-copy-isolation", "remaining-augment-effects-and-coin-grants" };
        }

        private static void ConfigurableLobby()
        {
            var h = new Harness(lobbyOptions: new LobbySettings { earlyTurnCoins = 7, lateTurnCoins = 11,
                publicRevealDays = 8, informationStartDay = 5, informationEndDay = 12 });
            Check(h.Info.GetCoins("STOCK", "P1") == 7, "configured grant");
            var state = h.Room.Snapshot();
            Check(!state.publicSelectionActive && state.publicInformation.Length == 6, "every company is prepared automatically");
            foreach (var choice in state.publicInformation.Where(c => c.companyId != "BANK"))
                Check(choice.days.SequenceEqual(Enumerable.Range(5, 8)), "public information obeys the configured inclusive range");
            Check(state.publicInformation.Single(c => c.companyId == "BANK").days.SequenceEqual(Enumerable.Range(0, 31)), "BANK ignores the hidden-information boundary");
            foreach (var invalid in new[] { new LobbySettings { informationEndDay = 26 }, new LobbySettings { informationStartDay = -1 },
                new LobbySettings { informationStartDay = 20, informationEndDay = 10 }, new LobbySettings { publicRevealDays = 26 },
                new LobbySettings { daySeconds = 0 }, new LobbySettings { earlyTurnCoins = -1 } }) Check(!invalid.IsValid, "invalid options rejected");
            var copy = DtoCopy.Copy(state); copy.lobbySettings.informationEndDay = 0; copy.publicInformation[0].days[0] = 99;
            Check(h.Room.Snapshot().lobbySettings.informationEndDay == 12 && h.Room.Snapshot().publicInformation.All(c => c.days.All(d => d <= 30)), "settings and dates copied");
            Check(h.Send(1, "SET_LOBBY_SETTINGS", new CommandPayload { lobbySettings = new LobbySettings() }).errorCode == "WRONG_PHASE", "rules lock after start");
            var zero = new Harness(lobbyOptions: new LobbySettings { publicRevealDays = 0 });
            Check(zero.Room.Snapshot().publicInformation.Length == 1 && zero.Room.Snapshot().publicInformation[0].companyId == "BANK", "zero public count preserves BANK visibility");
        }
        private static void Draft()
        {
            var h = new Harness(); h.Choose(); h.FinishInfo();
            Func<int,string,int,CommandResult> position = (player, company, target) => h.Send(player, StockRules.Position,
                new CommandPayload { shareOrders = new[] { new ShareOrder { companyId = company, targetShares = target } } });
            Check(position(3, "AI", 1).success && !position(1, "AI", 11).success, "position requires enough drafted shares");
            Check(position(1, "AI", 10).success, "full entry before day one");
            h.Clock.Seconds += 2;
            Check(position(1, "AI", 4).success && h.Market.ProcessedDay == 1, "day-one mark precedes same-boundary partial exit");
            h.Clock.Seconds += 2; h.Room.Tick();
            Check(position(1, "AI", 0).success && position(1, "AI", 6).success, "exit all and re-enter");
            h.Clock.Seconds += 2; h.Room.Tick(); Check(position(1, "AI", 0).success, "exit at third close");
            h.Deadline();
            var investment = h.Market.GetRevealedMarket(new RequestContext("STOCK", 1, Protocol.Reveal))
                .Single(c => c.companyId == "AI").investments.Single(i => i.playerId == "P1");
            Check(investment.intervals.Single().entryDay == 1 && investment.intervals.Single().exitDay == 3, "history reflects only days invested");
            var prices = h.Market.GetWindow(1, "AI", 1, 3).Select(v => (10000m + v) / 10000m).ToArray();
            // A live buy fills immediately at the currently revealed day's close, so subsequent days reflect full moves.
            decimal gain = 10 * (prices[0] - 1m) + 4 * (prices[1] - prices[0]) + 6 * (prices[2] - prices[1]);
            Check(investment.returnBps == (int)Math.Round(10000m * gain / 10), "realized profits include partial exit and immediate re-entry on the revealed day");
        }
        private static void CloseFill()
        {
            // AI: day1 -500 (bearish), day2 +300 (bullish), day3 -200 (bearish), day4 +100.
            int[] deltas = { 0, -500, 300, -200, 100 };
            Func<int, MarketData> source = turn => new MarketData { turn = turn,
                companies = InvestmentRules.CompanyIds.Select(company => {
                    var values = new int[31];
                    for (int day = 1; day <= 30; day++) values[day] = values[day - 1] + (company == "AI" && day < deltas.Length ? deltas[day] : 0);
                    return new CompanyMarketData { companyId = company, dailyChangesBps = values, publicBundleIndices = Array.Empty<int>() };
                }).ToArray() };
            var m = new MarketService(source, new InvestmentRules { initialAssets = StockRules.InitialAssets, entryAtOpen = true, minHoldingDays = 1, maxHoldingDays = 30, maxIntervalsPerCompany = 0 });
            typeof(MarketService).GetProperty("StockEnabled").SetValue(m, true);
            m.BeginTurn(new RequestContext("FILL", 1, Protocol.Info), Players);
            m.BeginLiveTrading();
            Func<string, int, bool> buy = (player, shares) => m.SetPosition(new RequestContext("FILL", 1, Protocol.Investment, player),
                new ShareOrder { companyId = "AI", targetShares = shares }).Success;
            Func<string, PortfolioHolding> ai = player => m.GetPortfolio(player).holdings.Single(x => x.companyId == "AI");
            Func<string, long> value = player => m.GetLiveAssets().Single(r => r.playerId == player).totalAssets;
            long start = StockRules.InitialAssets;
            m.SimulateDay(); // Day 1 reveals at -500
            Check(buy("P1", 5), "P1 buys five on day 1 once day 1 is revealed");
            Check(ai("P1").averageEntryBps == -500 && ai("P1").entryDay == 1, "bearish candle: buy fills immediately on day 1 at its close");
            Check(value("P1") == start, "entering on day 1 starts with zero gain/loss on day 1");
            m.SimulateDay(); // Day 2 reveals at -200 (+300 move)
            Check(buy("P2", 10), "P2 buys ten on day 2 once day 2 is revealed");
            Check(ai("P2").averageEntryBps == -200 && ai("P2").entryDay == 2, "bullish candle: buy fills immediately on day 2 at its close");
            Check(value("P2") == start, "entering on day 2 starts with zero gain/loss on day 2");
            m.SimulateDay(); // Day 3 reveals at -400 (-200 move)
            Check(buy("P1", 10), "P1 adds five on day 3 once day 3 is revealed");
            Check(ai("P1").averageEntryBps == (5 * -500 + 5 * -400) / 10 && ai("P1").entryDay == 1, "average entry is weighted immediately by held shares");
            m.SimulateDay(); // Day 4 reveals at -300 (+100 move)
            // P1: first five +300 -200 +100, second five +100. P2: ten -200 +100.
            Check(value("P1") == start + (long)Math.Round(start * (5 * .02m + 5 * .01m) / 30, MidpointRounding.AwayFromZero), "P1 value follows immediate revealed-day fills");
            Check(value("P2") == start + (long)Math.Round(start * (10 * -.01m) / 30, MidpointRounding.AwayFromZero), "P2 value follows immediate revealed-day fills");
            Check(buy("P1", 5) && ai("P1").averageEntryBps == -500 && ai("P1").entryDay == 1,
                "partial liquidation preserves the entry price of retained shares");
            Check(buy("P1", 5) && ai("P1").averageEntryBps == -500,
                "unchanged target does not replace existing fills");
            Check(m.SetPosition(new RequestContext("FILL", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = 0 }).Success
                && ai("P1").entryDay == 0, "selling everything clears the average");
            var copy = DtoCopy.Copy(m.GetPortfolio("P2")).holdings.Single(x => x.companyId == "AI");
            Check(copy.averageEntryBps == -200 && copy.entryDay == 2, "average entry survives the client copy");
            m.BeginTurn(new RequestContext("FILL", 2, Protocol.Info), Players);
            OwnedAugments(m, "P3").Add("DOWNTURN_EXPLORER");
            m.BeginLiveTrading();
            Func<int, bool> sellShort = shares => m.SetPosition(new RequestContext("FILL", 2, Protocol.Investment, "P3"),
                new ShareOrder { companyId = "AI", targetShares = shares }).Success;
            m.SimulateDay();
            Check(sellShort(-3) && ai("P3").averageEntryBps == -500, "short entry records the revealed close");
            m.SimulateDay();
            Check(sellShort(-6) && ai("P3").averageEntryBps == -350 && ai("P3").entryDay == 1,
                "adding shorts preserves existing entry prices and weights new fills");
            Check(sellShort(-3) && ai("P3").averageEntryBps == -500, "partial short cover preserves remaining entry prices");
            var shortCopy = DtoCopy.Copy(m.GetPortfolio("P3")).holdings.Single(x => x.companyId == "AI");
            Check(shortCopy.averageEntryBps == ai("P3").averageEntryBps && shortCopy.liveProfit == ai("P3").liveProfit
                && shortCopy.liveReturnBps == ai("P3").liveReturnBps, "client copy preserves average entry and live short profit together");
            Check(sellShort(0) && ai("P3").entryDay == 0, "covering all shorts clears the entry price");
        }
        private static void PercentagePointSettlement()
        {
            var library = new StockPatternLibrary { registeredVersion = 2 };
            var flag = CustomStockPattern.Preset("SPACE", 2); flag.isBasePattern = true; flag.id = "zero-crossing";
            library.patterns.Add(flag); library.volatility.spaceBps = 10000; library.baseSettings.surgeMultiplier = 1;
            int seed = 0, zeroDay = -1;
            int[] values = null;
            for (; seed < 500; seed++)
            {
                values = PatternMarketGenerator.Inspect(seed, 1, "SPACE", library: library).DailyChangesBps;
                zeroDay = Array.FindIndex(values, v => v == -10000);
                if (zeroDay >= 1 && zeroDay < 30) break;
            }
            Check(zeroDay >= 1 && zeroDay < 30, "fixture reaches zero chart price before a held day");
            int heldDay = zeroDay + 1;
            var market = MarketService.CreateStockSystem(seed, library);
            market.BeginTurn(new RequestContext("PP", 1, Protocol.Info), Players);
            Check(market.SaveReservations(new RequestContext("PP", 1, Protocol.Info, "P1"), new[] {
                new Investment { companyId = "SPACE", intervals = new[] { new Interval { entryDay = heldDay, exitDay = heldDay } } }
            }).Success, "one-day plan starts at zero chart price");
            Check(market.TradeShares(new RequestContext("PP", 1, Protocol.Selection, "P1"), new[] {
                new ShareOrder { companyId = "SPACE", targetShares = 10 }
            }).Success, "ten slots allocated to percentage-point trade");
            market.LockPortfolios();
            var board = market.SettleTurn(new RequestContext("PP", 1, Protocol.Reveal));
            int delta = values[heldDay] - values[zeroDay];
            var profit = market.GetSettlementDetail(1).Single(p => p.playerId == "P1").companyProfits.Single(p => p.companyId == "SPACE");
            Check(profit.returnBps == Math.Max(-10000, delta), "single-day return equals chart delta even when entry chart price is zero");
            Check(Math.Abs(profit.profit - (decimal)StockRules.InitialAssets * 10 / 30 * profit.returnBps / 10000) <= 1, "turn capital and allocated slots determine profit without price division");
            Check(board.rows.All(p => p.totalAssets >= 0), "final assets retain existing zero floor");
        }
        private static void StockInformationMinute()
        {
            var clock = new TestClock(); var market = MarketService.CreateStockSystem(17);
            var room = new GameRoom("MINUTE", market, new SharedInformationService(market), clock);
            int sequence = 0;
            Func<int, string, CommandPayload, CommandResult> send = (player, type, payload) => room.ProcessCommand("minute" + player,
                new Command { type = type, requestId = "minute" + (++sequence), turn = room.Snapshot().turn, payload = payload });
            for (int i = 1; i <= 4; i++) room.Join("minute" + i, "Player " + i);
            for (int i = 1; i <= 4; i++) Check(send(i, "SET_READY", new CommandPayload { ready = true }).success, "ready for real default game");
            Check(send(1, "START_GAME", null).success, "start real default game");
            for (int i = 1; i <= 4; i++) Check(send(i, StockRules.Choose, new CommandPayload { augmentId = market.GetPortfolio("P" + i).candidates[0] }).success, "select initial augment");
            double deadline = room.Snapshot().phaseEndsAtServerSeconds;
            Check(room.Snapshot().phase == Protocol.Info && deadline - clock.Seconds == 60, "default server deadline is one minute");
            clock.Seconds = deadline - .001; room.Tick();
            Check(room.Snapshot().phase == Protocol.Info, "information remains open before sixty seconds");
            clock.Seconds = deadline; room.Tick();
            Check(room.Snapshot().phase == Protocol.Investment, "sixty-second deadline starts live trading");
        }

        private static void Timeline()
        {
            Check(GameSettings.StockGame.InfoSeconds == 60, "real stock game information phase lasts sixty seconds");
            var h = new Harness(); h.Choose(); h.FinishInfo(); h.Room.DrainMessages();
            double start = h.Clock.Seconds;
            Check(h.Market.ProcessedDay == 0 && !h.Room.DrainMessages().Any(m => m.Message.type == "MARKET_REVEAL"), "market remains hidden until plans are final");
            Check(h.Room.Snapshot().phaseEndsAtServerSeconds == start + 60 + StockRules.FinalDayPauseSeconds, "sixty seconds of live trading plus final-day pause");
            for (int day = 1; day <= 30; day++) {
                h.Clock.Seconds = start + day * 2 - .001; h.Room.Tick();
                Check(h.Market.ProcessedDay == day - 1, "no early close");
                h.Clock.Seconds += .001; h.Room.Tick();
                var view = h.Room.DrainMessages().Last(d => d.PlayerId == "P1" && d.Message.type == "PLAYER_VIEW").Message.playerView;
                Check(view.portfolio.processedDay == day && view.companies.All(c =>
                    c.visibleWindows.Single(w => w.source == "MARKET").dailyChangesBps.Length == day), "all companies reveal one more day");
            }
            Check(h.Room.Snapshot().phase == Protocol.Investment && h.Market.ProcessedDay == 30, "day thirty close pauses in live view before reveal");
            h.Clock.Seconds = start + 60 + StockRules.FinalDayPauseSeconds - .001; h.Room.Tick();
            Check(h.Room.Snapshot().phase == Protocol.Investment, "final-day pause lasts full two seconds");
            h.Deadline();
            Check(h.Room.Snapshot().phase == Protocol.Reveal && h.Market.ProcessedDay == 30, "pause expiry ends trading");
            Check(h.Room.DrainMessages().Count(m => m.Message.type == "MARKET_REVEAL") == 4, "one market reveal per player");
        }
        private static void ConfiguredDayTiming()
        {
            foreach (int seconds in new[] { 1, 5, 60 }) {
                var h = new Harness(lobbyOptions: new LobbySettings { daySeconds = seconds });
                h.Choose(); h.FinishInfo();
                double start = h.Clock.Seconds;
                Check(h.Room.Snapshot().lobbySettings.daySeconds == seconds, "configured day duration is public");
                Check(h.Room.Snapshot().phaseEndsAtServerSeconds == start + 30 * seconds + StockRules.FinalDayPauseSeconds, "investment deadline uses thirty configured days plus final-day pause");
                Check(!StockRules.CurrentDay(h.Room.Snapshot(), h.Market.GetPortfolio("P1")).HasValue, "no day is highlighted before day one reveals");
                h.Clock.Seconds = start + seconds - .001; h.Room.Tick();
                Check(h.Market.ProcessedDay == 0, "no premature close");
                h.Clock.Seconds = start + seconds; h.Room.Tick();
                Check(h.Market.ProcessedDay == 1 && StockRules.CurrentDay(h.Room.Snapshot(), h.Market.GetPortfolio("P1")) == 1, "one configured interval reveals and highlights day one");
                h.Clock.Seconds = start + 3 * seconds + .25; h.Room.Tick();
                Check(h.Market.ProcessedDay == 3, "late frames process every elapsed configured interval");
                Check(h.Room.SetPaused(true), "pause configured timeline");
                h.Clock.Seconds += 100; h.Room.Tick();
                Check(h.Market.ProcessedDay == 3 && StockRules.CurrentDay(h.Room.Snapshot(), h.Market.GetPortfolio("P1")) == 3, "pause keeps the current day fixed");
                Check(h.Room.SetPaused(false), "resume configured timeline");
                h.Clock.Seconds += seconds; h.Room.Tick();
                Check(h.Market.ProcessedDay == 4, "resume continues with the configured interval");
                h.Clock.Seconds = start + 100 + 30 * seconds - .001; h.Room.Tick();
                Check(h.Market.ProcessedDay == 29 && StockRules.CurrentDay(h.Room.Snapshot(), h.Market.GetPortfolio("P1")) == 29, "day twenty-nine stays highlighted until day thirty reveals");
                h.Clock.Seconds += .001; h.Room.Tick();
                Check(h.Market.ProcessedDay == 30 && h.Room.Snapshot().phase == Protocol.Investment && StockRules.CurrentDay(h.Room.Snapshot(), h.Market.GetPortfolio("P1")) == 30, "day thirty reveals and holds highlighted for final-day pause");
                h.Clock.Seconds += StockRules.FinalDayPauseSeconds - .001; h.Room.Tick();
                Check(h.Room.Snapshot().phase == Protocol.Investment, "final-day pause remains active before two seconds");
                h.Clock.Seconds += .001; h.Room.Tick();
                Check(h.Market.ProcessedDay == 30 && h.Room.Snapshot().phase == Protocol.Reveal, "last configured close starts market reveal after pause");
                Check(!StockRules.CurrentDay(h.Room.Snapshot(), h.Market.GetPortfolio("P1")).HasValue, "current-day highlight ends with live trading");
            }
        }
        private static void PickBudget()
        {
            var h = new Harness(); h.Choose(); h.FinishPublic();
            var plan = new Investment { companyId = "AI", intervals = new[] { new Interval { entryDay = 3, exitDay = 5 } } };
            Check(h.Send(2, "SAVE_TRADE_PLAN", new CommandPayload { investments = new[] { plan } }).success, "private range saved during info");
            h.FinishInfo();
            Check(h.Market.GetReservations("P2").Single().intervals.Single().exitDay == 5 && h.Market.GetReservations("P1").Length == 0, "plan survives transition privately");
            Check(h.Trade(4, "AI", 10).success && h.Trade(2, "AI", 10).success && !h.Trade(1, "AI", 1).success, "simultaneous shared supply");
            h.Clock.Seconds += 2;
            Check(h.Trade(4, "AI", 6).success && h.Trade(1, "AI", 4).success, "sale immediately frees shares for another player");
            Check(h.Trade(2, "BIO", 10).success && h.Trade(2, "BANK", 10).success && !h.Trade(2, "FOOD", 1).success, "total capacity applies across companies");
            var fills = DtoCopy.Copy(h.Room.Snapshot()).shareMarket.Single(c => c.companyId == "AI").fills;
            Check(fills.Length == 4 && fills[2].playerId == "P4" && fills[2].day == 1 && fills[2].quantity == -4 && fills[3].quantity == 4, "public fills record partial sale and same-day buy");
        }
        private static void TurnSnapshots()
        {
            var store = new ClientStateStore();
            var previous = new PlayerView { turn = 1, phase = Protocol.Result, recipientPlayerId = "P1",
                ownInvestments = new[] { new Investment { companyId = "AI", intervals = new[] { new Interval { entryDay = 1, exitDay = 5 } } } } };
            store.SetPublicState(new PublicState { turn = 1, phase = Protocol.Result, serverElapsedSeconds = 100, phaseEndsAtServerSeconds = 105 });
            store.SetPlayerView(previous);
            store.MarkPhaseCompleted("old-done", 1, Protocol.Result);
            Check(store.OrderLocked, "previous turn starts locked");
            var current = new PublicState { turn = 2, phase = Protocol.Info, serverElapsedSeconds = 105, phaseEndsAtServerSeconds = 165 };
            store.SetPublicState(current);
            Check(store.View == null && !store.OrderLocked && !store.HasPending("SUBMIT_INVESTMENT"), "new public turn cannot retain previous holdings or locked order controls");
            Check(store.SetPlayerView(previous) == ApplyOutcome.Stale && store.View == null, "late previous-turn private view cannot restore stale buttons");
            store.SetPlayerView(new PlayerView { turn = 3, phase = StockRules.AugmentPhase, recipientPlayerId = "P1" });
            Check(store.Public == null && store.CurrentTurn == 3, "private snapshot arriving first cannot keep a previous-turn timer");
            store.SetPublicState(new PublicState { turn = 3, phase = StockRules.AugmentPhase, serverElapsedSeconds = 170, phaseEndsAtServerSeconds = 190 });
            Check(store.View.turn == store.Public.turn && !store.OrderLocked, "matching snapshots resume an unlocked current turn");

            var h = new Harness(); h.Choose(); h.FinishInfo(); h.Room.DrainMessages();
            var before = h.Room.Snapshot();
            h.Clock.Seconds += .5; h.Room.Tick();
            var deliveries = h.Room.DrainMessages();
            Check(deliveries.Count(d => d.Message.type == "PUBLIC_STATE") == 4, "server refreshes every client's authoritative timer twice per second");
            Check(h.Room.Snapshot().selectionDeadlineAtServerSeconds == before.selectionDeadlineAtServerSeconds && h.Room.Snapshot().selectionIndex == before.selectionIndex,
                "periodic synchronization never restarts or extends a purchase window");
            Check(h.Send(1, "GET_PLAYER_VIEW").success, "explicit resynchronization is supported");
            deliveries = h.Room.DrainMessages();
            Check(deliveries.Any(d => d.PlayerId == "P1" && d.Message.type == "PUBLIC_STATE") && deliveries.Any(d => d.PlayerId == "P1" && d.Message.type == "PLAYER_VIEW"),
                "resynchronization returns matching deadlines and private player data");
            Check(deliveries.All(d => d.PlayerId == "P1"), "private resynchronization never leaks to other players");
        }
        private static void CompanyOnlyPublicPicks()
        {
            var h = new Harness(lobbyOptions: new LobbySettings { earlyTurnCoins = 40 }); h.Choose();
            var state = h.Room.Snapshot();
            Check(!state.publicSelectionActive, "no player public-pick round remains");
            foreach (var company in InvestmentRules.CompanyIds)
            {
                var days = state.publicInformation.Single(c => c.companyId == company).days;
                Check(days.Length == (company == "BANK" ? 31 : 5) && days.Distinct().Count() == days.Length, "unique public dates for every company");
                Check(company == "BANK" || days.All(d => d >= 1 && d <= 25), "hidden dates cannot be public information");
                foreach (string player in Players)
                {
                    var view = h.Info.BuildPlayerView(new RequestContext("STOCK", 1, Protocol.Info, player), h.Market.GetOwnInvestmentState(player));
                    var known = InformationWindowRules.KnownDays(view.companies.Single(c => c.companyId == company));
                    Check(Enumerable.Range(1, 30).All(d => known[d].HasValue == days.Contains(d)), "all players see exactly the same initial dates");
                }
            }
            int initial = h.Info.GetCoins("STOCK", "P1");
            var request = new Command { type = "BUY_INFORMATION_WINDOW", requestId = "random-replay", turn = 1,
                payload = new CommandPayload { companyId = "AI", startDay = 30, endDay = 30, informationDays = 3 } };
            Check(h.Room.ProcessCommand("c1", request).success && h.Room.ProcessCommand("c1", request).success, "random purchase is replay safe and ignores chosen dates");
            Check(h.Info.GetCoins("STOCK", "P1") == initial - 3, "only three coins charged once");
            request.payload.informationDays = 2;
            Check(h.Room.ProcessCommand("c1", request).errorCode == "REQUEST_ID_CONFLICT", "purchase count is fingerprinted");
            Check(h.Send(1, "BUY_INFORMATION_WINDOW", new CommandPayload { companyId = "BANK" }).errorCode == "ALREADY_VISIBLE", "BANK cannot be charged");
            for (int i = 0; i < 17; i++) Check(h.Send(1, "BUY_INFORMATION_WINDOW", new CommandPayload { companyId = "AI" }).success, "every purchase exposes a new date");
            Check(h.Send(1, "BUY_INFORMATION_WINDOW", new CommandPayload { companyId = "AI" }).errorCode == "ALREADY_VISIBLE", "stop at exhaustion without charging");
            var own = h.Info.BuildPlayerView(new RequestContext("STOCK", 1, Protocol.Info, "P1"), h.Market.GetOwnInvestmentState("P1"));
            var other = h.Info.BuildPlayerView(new RequestContext("STOCK", 1, Protocol.Info, "P2"), h.Market.GetOwnInvestmentState("P2"));
            Check(InformationWindowRules.KnownDays(own.companies.Single(c => c.companyId == "AI")).Skip(1).Take(25).All(v => v.HasValue), "all allowed AI dates eventually visible");
            Check(own.companies.Single(c => c.companyId == "AI").visibleWindows.Where(w => w.source == "PURCHASED").All(w => w.startDay <= 25), "purchases never reveal hidden days");
            Check(other.companies.All(c => c.visibleWindows.All(w => w.source != "PURCHASED")), "paid information stays private");
            foreach (var company in own.companies)
                company.visibleWindows = new[] { new VisibleInformationWindow { startDay = 1, dailyChangesBps = new int[25] } };
            var strategy = new BlackWhale.Bots.InformationBotStrategy(2, new BlackWhale.Bots.BotPolicy(BlackWhale.Bots.BotDifficulty.Hard));
            Check(strategy.NextRandomPurchase(own, new LobbySettings()) == null, "BOT does not buy hidden dates after exhausting the allowed range");
            own.companies.Single(c => c.companyId == "BIO").visibleWindows = Array.Empty<VisibleInformationWindow>();
            Check(strategy.NextRandomPurchase(own, new LobbySettings()).CompanyId == "BIO", "BOT buys only a company with eligible unknown dates");
        }
        private static void Bank()
        {
            var m = MarketService.CreateStockSystem(19); m.BeginTurn(new RequestContext("BANK", 1, Protocol.Info), Players);
            var bank = m.GetShareMarket().Single(c => c.companyId == "BANK");
            Check(bank.totalShares == 120 && bank.owners.All(o => o.shares == 0), "all four players automatically deposit thirty shares");
            Check(m.TradeShares(new RequestContext("BANK", 1, Protocol.Selection, "P1"), new[] { new ShareOrder { companyId = "BANK", targetShares = 1 } }).ErrorCode == "AUTOMATIC_BANK", "BANK needs no manual order");
            m.LockPortfolios(); var board = m.SettleTurn(new RequestContext("BANK", 1, Protocol.Reveal));
            Check(board.rows.All(r => r.totalAssets == StockRules.InitialAssets * (10000 + m.GetWindow(1, "BANK", 30, 1)[0]) / 10000), "every unused slot earns BANK returns");
        }
        private static void Settlement()
        {
            var m = MarketService.CreateStockSystem(19);
            m.BeginTurn(new RequestContext("S", 1, Protocol.Info), Players);
            var ctx = new RequestContext("S", 1, Protocol.Investment, "P1");
            var range = new Interval { entryDay = 3, exitDay = 5 };
            Check(m.TradeShares(new RequestContext("S",1,Protocol.Selection,"P1"), new[] { new ShareOrder { companyId="AI",targetShares=10 } }).Success, "reserve supply");
            Check(m.SaveReservations(ctx, new[] { new Investment { companyId = "AI", intervals = new[] { range } } }).Success, "range saved after shares purchased");
            Func<int> bank = () => m.GetShareMarket().Single(c => c.companyId=="BANK").owners[0].shares;
            Check(bank() == 30, "waiting slots earn BANK");
            m.SimulateDay(); m.SimulateDay(); m.SimulateDay();
            Check(bank() == 20, "ten slots enter on day three");
            m.SimulateDay(); m.SimulateDay();
            Check(bank() == 30 && m.GetPortfolio("P1").usedSlots==0, "sale returns supply and deposits");
            m.LockPortfolios();
            var board=m.SettleTurn(new RequestContext("S",1,Protocol.Reveal));
            Func<string,int,decimal> price=(id,d)=>10000m+m.GetWindow(1,id,d,1)[0];
            decimal mixed = price("BANK",2) - 10000m + price("AI",5) - price("AI",2) + price("BANK",30) - price("BANK",5);
            decimal expected = StockRules.InitialAssets * (10000m + mixed / 3m + (price("BANK",30) - 10000m) * 2m / 3m) / 10000m;
            Check(Math.Abs(board.rows.Single(v=>v.playerId=="P1").totalAssets-expected)<=1, "actual entry/exit and BANK valuation");
            var bankPrices = new[] { 0 }.Concat(m.GetWindow(1, "BANK", 1, 30)).ToArray();
            Check(Enumerable.Range(1, 30).All(d => Math.Abs(bankPrices[d] - bankPrices[d - 1]) <= 600), "BANK base patterns respect configured surge limit");
        }
        private sealed class LocalClient : IGameClient
        {
            private readonly Harness harness;
            private readonly int player;
            public event Action<ServerMessage> MessageReceived;
            public LocalClient(Harness harness, int player) { this.harness = harness; this.player = player; }
            public void SendCommand(Command command)
            { Check(harness.Room.ProcessCommand("c" + player, command).success, "developer client command " + command.type); }
            public void Receive(ServerMessage message) => MessageReceived?.Invoke(message);
            public void Pump() { }
            public void Dispose() { }
        }
        private static void DeveloperMode()
        {
            var h = new Harness(TimerMode.Developer); h.Choose();
            h.Clock.Seconds += 1000; h.Room.Tick();
            Check(h.Room.Snapshot().phase == Protocol.Info && h.Market.ProcessedDay == 0, "developer information has no clock");
            Check(h.Send(2, "DEV_NEXT").errorCode == "HOST_ONLY", "only host may control stages");
            int coins = h.Info.GetCoins("STOCK", "P1");
            var publicDays = h.Room.Snapshot().publicInformation.SelectMany(c => c.days.Select(d => c.companyId + ":" + d)).ToArray();
            Check(h.Send(1, "BUY_INFORMATION_WINDOW", new CommandPayload { companyId = "BIO" }).success, "buy before reset");
            Check(h.Send(1, "DEV_RESET").success && h.Info.GetCoins("STOCK", "P1") == coins, "information reset restores coins and purchases");
            Check(h.Room.Snapshot().publicInformation.SelectMany(c => c.days.Select(d => c.companyId + ":" + d)).SequenceEqual(publicDays), "reset keeps the same public random draw");
            Check(h.Room.ProcessCommand("c1", new Command { type = "DEV_NEXT", turn = 1, requestId = "stale-control" }).errorCode == "STALE_DEVELOPER_STATE", "old revision cannot act after reset");
            Check(h.Send(1, "BUY_INFORMATION_WINDOW", new CommandPayload { companyId = "BIO" }).success, "buy after reset");
            Check(h.Send(1, "DEV_NEXT").success && h.Room.Snapshot().phase == Protocol.Investment, "host confirmation starts investing");
            Check(h.Trade(1, "AI", 5).success && h.Send(1, "DEV_NEXT").success && h.Send(1, "DEV_NEXT").success && h.Market.ProcessedDay == 2, "confirm exactly one day at a time");
            h.Clock.Seconds += 1000; h.Room.Tick(); Check(h.Market.ProcessedDay == 2, "manual investing never auto advances");
            Check(h.Send(1, "DEV_TIMER").success && h.Room.Snapshot().developerTimerRunning, "timer resumes from current close");
            h.Clock.Seconds += 1.999; h.Room.Tick(); Check(h.Market.ProcessedDay == 2, "resumed timer does not skip days");
            h.Clock.Seconds += .001; h.Room.Tick(); Check(h.Market.ProcessedDay == 3, "one resumed interval closes the next day");
            Check(h.Send(1, "DEV_TIMER").success, "timer can be stopped"); h.Clock.Seconds += 1000; h.Room.Tick();
            Check(h.Market.ProcessedDay == 3, "stopped timer remains manual");
            Check(h.Send(1, "DEV_RESET").success && h.Market.ProcessedDay == 0 && h.Market.GetPortfolio("P1").usedSlots == 0, "investment reset restores positions and day");
            Check(h.Info.GetCoins("STOCK", "P1") == coins - 1, "investment reset keeps completed information purchases");
            Check(h.Send(1, "DEV_PREVIOUS").success && h.Room.Snapshot().phase == Protocol.Info && h.Info.GetCoins("STOCK", "P1") == coins, "previous stage restores information-stage entry");
            Check(h.Send(1, "DEV_NEXT").success, "re-enter investment");
            for (int day = 0; day < 30; day++) Check(h.Send(1, "DEV_NEXT").success, "manual close");
            Check(h.Room.Snapshot().phase == Protocol.Reveal && h.Market.ProcessedDay == 30, "last confirmation reveals market");
            Check(h.Send(1, "DEV_NEXT").success && h.Room.Snapshot().phase == Protocol.Result, "confirm settlement");
            long assets = h.Market.GetAssets("P1");
            Check(h.Send(1, "DEV_PREVIOUS").success && h.Market.GetAssets("P1") == StockRules.InitialAssets, "back from results rolls back settlement exactly");
            Check(h.Send(1, "DEV_NEXT").success && h.Market.GetAssets("P1") == assets, "settling again never duplicates gains");
            var store = new ClientStateStore();
            store.SetPublicState(new PublicState { turn = 1, phase = Protocol.Result, developerMode = true });
            store.SetPlayerView(new PlayerView { turn = 1, ownInvestments = new[] { new Investment { companyId = "AI" } } });
            store.MarkPhaseCompleted("done", 1, Protocol.Info);
            store.SetPublicState(new PublicState { turn = 1, phase = Protocol.Info, developerMode = true, developerRevision = 1 });
            Check(!store.OrderLocked && store.View == null && !store.IsPhaseCompleted(1, Protocol.Info), "client reset clears stale locks and completions");
        }
        private static void BankIntervals()
        {
            var m = MarketService.CreateStockSystem(19);
            m.BeginTurn(new RequestContext("B", 1, Protocol.Info), Players);
            var ctx = new RequestContext("B", 1, Protocol.Investment, "P1");
            var bank = new Investment { companyId = "BANK", intervals = new[] {
                new Interval { entryDay = 3, exitDay = 5 }, new Interval { entryDay = 10, exitDay = 12 } } };
            Check(m.SubmitInvestment(ctx, new[] { bank }).Success, "BANK may be reserved without purchasing shares");
            Check(m.GetReservations("P1").Single().intervals.Length == 2, "multiple BANK ranges retained");
            m.GetReservations("P1")[0].intervals[0].entryDay = 1;
            Check(m.GetReservations("P1")[0].intervals[0].entryDay == 3, "BANK reservation copy isolated");
            Check(m.TradeShares(new RequestContext("B", 1, Protocol.Selection, "P3"), new[] { new ShareOrder { companyId = "AI", targetShares = 10 } }).Success, "stock slots reserved alongside BANK");
            Check(m.SubmitInvestment(new RequestContext("B", 1, Protocol.Investment, "P3"), new[] { bank,
                new Investment { companyId = "AI", intervals = new[] { new Interval { entryDay = 3, exitDay = 5 } } } }).Success, "stock and BANK intervals may overlap for different slots");
            var p4 = new RequestContext("B", 1, Protocol.Investment, "P4");
            Check(!m.SaveReservations(p4, new[] { new Investment { companyId = "BANK", intervals = new[] { new Interval { entryDay = 8, exitDay = 3 } } } }).Success, "invalid BANK interval rejected");
            Check(m.SaveReservations(p4, new[] { bank }).Success && m.SaveReservations(p4, Array.Empty<Investment>()).Success, "removing BANK reservation restores default");
            m.LockPortfolios(); var board = m.SettleTurn(new RequestContext("B", 1, Protocol.Reveal));
            Func<int, decimal> price = d => 10000m + m.GetWindow(1, "BANK", d, 1)[0];
            decimal expected = StockRules.InitialAssets * (10000m + price(5) - price(2) + price(12) - price(9)) / 10000m;
            Check(Math.Abs(board.rows.Single(v => v.playerId == "P1").totalAssets - expected) <= 1, "BANK interest only accrues within reserved intervals");
            Check(board.rows.Single(v => v.playerId == "P2").totalAssets == StockRules.InitialAssets * (10000 + m.GetWindow(1, "BANK", 30, 1)[0]) / 10000, "unconfigured BANK preserves full-period return");
            long nextAssets = board.rows.Single(v => v.playerId == "P1").totalAssets;
            decimal stockGain = m.GetWindow(1, "AI", 5, 1)[0] - m.GetWindow(1, "AI", 2, 1)[0];
            decimal mixed = StockRules.InitialAssets * (10000m + stockGain / 3 + (price(5) - price(2)) * 2 / 3 + price(12) - price(9)) / 10000m;
            Check(Math.Abs(board.rows.Single(v => v.playerId == "P3").totalAssets - mixed) <= 2, "BANK accrues only on idle slots, without double counting stock gains");
            Check(board.rows.Single(v => v.playerId == "P4").totalAssets == board.rows.Single(v => v.playerId == "P2").totalAssets, "deleted BANK reservation restores full-period return");
            m.BeginTurn(new RequestContext("B", 2, Protocol.Info), Players);
            Check(m.GetReservations("P1").Length == 0, "new turn clears BANK reservation");
            m.LockPortfolios(); board = m.SettleTurn(new RequestContext("B", 2, Protocol.Reveal));
            Check(Math.Abs(board.rows.Single(v => v.playerId == "P1").totalAssets - nextAssets * (1 + m.GetWindow(2, "BANK", 30, 1)[0] / 10000m)) <= 1, "next turn restores full-period BANK");
        }
        private static List<string> OwnedAugments(MarketService market, string id)
        {
            var dictionary = (IDictionary)typeof(MarketService).GetField("stockPlayers", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(market);
            var player = dictionary[id]; return (List<string>)player.GetType().GetField("Augments").GetValue(player);
        }
        private static void Augments()
        {
            var h = new Harness();
            foreach (var id in Players) Check(h.Market.GetPortfolio(id).candidates.Distinct().Count() == 3 && !h.Market.GetPortfolio(id).candidates.Contains("FLEXIBLE"), "three distinct candidates exclude the effect now provided by default");
            Check(h.Send(1, StockRules.Choose, new CommandPayload { augmentId = "not-a-candidate" }).errorCode == "INVALID_AUGMENT", "cannot invent an augment"); h.Choose(); h.FinishInfo();
            var order = new Command { type = StockRules.Position, requestId = "share-replay", turn = 1, payload = new CommandPayload { shareOrders = new[] { new ShareOrder { companyId = "FOOD", targetShares = 5 } } } };
            Check(h.Room.ProcessCommand("c2", order).success && h.Room.ProcessCommand("c2", order).success, "share request replay does not advance twice");
            order.payload.shareOrders[0].targetShares = 4; Check(h.Room.ProcessCommand("c2", order).errorCode == "REQUEST_ID_CONFLICT", "share quantities included in fingerprint");
        }
        private static void Rerolls()
        {
            var h = new Harness();
            var initial = h.Market.GetPortfolio("P1");
            var other = h.Market.GetPortfolio("P2").candidates;
            var seen = new HashSet<string>(initial.candidates);
            double deadline = h.Room.Snapshot().phaseEndsAtServerSeconds;
            var restore = h.Market.CaptureDeveloperCheckpoint("STOCK");
            var first = new Command { type = StockRules.Reroll, requestId = "reroll-replay", turn = 1,
                payload = new CommandPayload { augmentId = initial.candidates[0] } };
            Check(h.Room.ProcessCommand("c1", first).success, "reroll first slot through server command");
            string replacement = h.Market.GetPortfolio("P1").candidates[0];
            Check(h.Room.ProcessCommand("c1", first).success && h.Market.GetPortfolio("P1").candidates[0] == replacement,
                "retrying the same request does not reroll twice");
            Check(h.Send(1, StockRules.Reroll, new CommandPayload { augmentId = replacement }).errorCode == "AUGMENT_ALREADY_REROLLED", "one reroll per slot");
            Check(h.Send(1, StockRules.Choose, new CommandPayload { augmentId = initial.candidates[0] }).errorCode == "INVALID_AUGMENT", "discarded candidate cannot be selected");
            seen.Add(replacement);
            for (int i = 1; i < 3; i++) {
                var before = h.Market.GetPortfolio("P1").candidates;
                Check(h.Send(1, StockRules.Reroll, new CommandPayload { augmentId = before[i] }).success, "each remaining slot rerolls independently");
                var after = h.Market.GetPortfolio("P1");
                Check(before.Where((id, index) => index != i).SequenceEqual(after.candidates.Where((id, index) => index != i)), "other slots stay unchanged");
                Check(seen.Add(after.candidates[i]), "replacement was never offered before");
            }
            Check(seen.Count == 6 && h.Market.GetPortfolio("P1").candidateRerolled.All(v => v), "six distinct candidates across three one-time rerolls");
            Check(h.Room.Snapshot().phaseEndsAtServerSeconds == deadline && h.Market.GetPortfolio("P2").candidates.SequenceEqual(other), "rerolls preserve timer and other players' candidates");
            var snapshot = h.Market.GetPortfolio("P1");
            var copy = DtoCopy.Copy(snapshot); copy.candidateRerolled[0] = false;
            Check(snapshot.candidateRerolled[0] && h.Market.GetPortfolio("P1").candidateRerolled[0], "reroll snapshots and UI copies are isolated");
            restore();
            Check(h.Market.GetPortfolio("P1").candidates.SequenceEqual(initial.candidates) && !h.Market.GetPortfolio("P1").candidateRerolled.Any(v => v), "developer rewind restores the candidates and unused rerolls");
            Check(h.Send(1, StockRules.Reroll, new CommandPayload { augmentId = initial.candidates[0] }).success && h.Market.GetPortfolio("P1").candidates[0] == replacement, "rewind also restores the deterministic replacement deck");
            h.Deadline();
            Check(h.Market.GetPortfolio("P1").augments.SequenceEqual(new[] { replacement }), "timeout selects the current first candidate");
            Check(h.Send(1, StockRules.Reroll, new CommandPayload { augmentId = replacement }).errorCode == "WRONG_PHASE", "rerolls are blocked outside selection");
        }

        private static void DownturnExplorer()
        {
            int[] deltas = { 0, -1000, -1000, 500, -800, 400 };
            Func<int, MarketData> source = turn => new MarketData { turn = turn,
                companies = InvestmentRules.CompanyIds.Select(company => {
                    var values = new int[31];
                    for (int day = 1; day <= 30; day++) values[day] = values[day - 1] + (company == "AI" && day < deltas.Length ? deltas[day] : company == "BANK" ? -10 : 0);
                    return new CompanyMarketData { companyId = company, dailyChangesBps = values, publicBundleIndices = Array.Empty<int>() };
                }).ToArray() };
            var m = new MarketService(source, new InvestmentRules { initialAssets = StockRules.InitialAssets, entryAtOpen = true, minHoldingDays = 1, maxHoldingDays = 30, maxIntervalsPerCompany = 0 });
            typeof(MarketService).GetProperty("StockEnabled").SetValue(m, true);
            m.BeginTurn(new RequestContext("DOWN", 1, Protocol.Info), Players);
            OwnedAugments(m, "P1").Add("DOWNTURN_EXPLORER");
            m.BeginLiveTrading();
            // 하락장 탐색기가 없으면 공매도(음수 수량) 거절, 하락장 탐색기 보유 시 BANK 포함 전 종목 하락 전용(양수 매수 거절)
            Check(m.SetPosition(new RequestContext("DOWN", 1, Protocol.Investment, "P2"), new ShareOrder { companyId = "AI", targetShares = -1 }).ErrorCode == "SHARE_LIMIT", "short requires downturn explorer");
            Check(m.SetPosition(new RequestContext("DOWN", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = 1 }).ErrorCode == "SHARE_LIMIT", "downturn explorer trades stocks in short-only mode");
            Check(m.SetPosition(new RequestContext("DOWN", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "BANK", targetShares = 1 }).ErrorCode == "SHARE_LIMIT", "BANK also obeys short-only mode under downturn explorer");
            Check(m.SetPosition(new RequestContext("DOWN", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "BANK", targetShares = -1 }).Success, "BANK can be shorted with downturn explorer");
            Check(m.SetPosition(new RequestContext("DOWN", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "BANK", targetShares = 0 }).Success, "clear BANK short before AI test");
            // P1은 AI 10주 숏 진입(-10, 개인 한도 10주), P2는 AI 10주 롱 진입(+10), P3는 잔여 0주(1주 거절)
            Check(m.SetPosition(new RequestContext("DOWN", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = -11 }).ErrorCode == "SHARE_LIMIT", "downturn explorer personal limit is 10 shares");
            Check(m.SetPosition(new RequestContext("DOWN", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = -10 }).Success, "short entry from zero");
            Check(m.SetPosition(new RequestContext("DOWN", 1, Protocol.Investment, "P2"), new ShareOrder { companyId = "AI", targetShares = 10 }).Success, "long entry shares remaining supply");
            Check(m.SetPosition(new RequestContext("DOWN", 1, Protocol.Investment, "P3"), new ShareOrder { companyId = "AI", targetShares = 1 }).ErrorCode == "INSUFFICIENT_SHARES", "short and long share the 20-share supply");
            Check(m.GetPortfolio("P1").usedSlots == 10 && m.GetPortfolio("P1").holdings.Single(h => h.companyId == "AI").activeShares == -10, "short occupies slots as negative activeShares");
            // 1~2일(-2000bps): 숏 P1은 +2000bps 수익, 3일(+500bps): 숏 P1은 -500bps 손실
            m.SimulateDay(); m.SimulateDay();
            var restore = m.CaptureDeveloperCheckpoint("DOWN");
            m.SimulateDay(); restore();
            Check(m.ProcessedDay == 2 && m.GetPortfolio("P1").holdings.Single(h => h.companyId == "AI").activeShares == -10, "checkpoint preserves short position");
            m.SimulateDay(); // day 3 (+500 -> short loses 500)
            m.SimulateDay(); // day 4 (-800 -> short gains 800)
            // day 4 종가 이후 숏 전량 청산(0주) -> 5일(+400) 상승 손실 회피, 하락 수익 2.5배 확정
            Check(m.SetPosition(new RequestContext("DOWN", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = 0 }).Success, "cover short back to zero");
            Check(m.GetPortfolio("P1").usedSlots == 0, "covering short frees slots");
            for (int day = 5; day <= 30; day++) m.SimulateDay();
            m.LockPortfolios();
            long estimate = m.GetLiveAssets().Single(v => v.playerId == "P1").totalAssets;
            m.SettleTurn(new RequestContext("DOWN", 1, Protocol.Reveal));
            var detail = m.GetSettlementDetail(1);
            int expectedShortBps = -(-1000 - 1000 + 500 - 800) * StockRules.DownturnMultiplierPct / 100; // +2300 * 2.5 = +5750 bps
            int expectedLongBps = deltas.Sum(); // -1900 bps
            Check(detail.Single(p => p.playerId == "P1").companyProfits.Single(c => c.companyId == "AI").returnBps == expectedShortBps, "short profit is multiplied 2.5x on drops");
            Check(detail.Single(p => p.playerId == "P2").companyProfits.Single(c => c.companyId == "AI").returnBps == expectedLongBps, "long retains raw market return");
            var revealedAi = m.GetRevealedMarket(new RequestContext("DOWN", 1, Protocol.Reveal)).Single(c => c.companyId == "AI").investments;
            Check(revealedAi.Single(p => p.playerId == "P1").intervals.Single().returnBps == 2300, "revealed short trade interval uses additive percentage points with flipped short sign");
            Check(revealedAi.Single(p => p.playerId == "P2").intervals.Single().returnBps == expectedLongBps, "revealed long trade interval includes entry day move without ratio distortion");
            Check(detail.Single(p => p.playerId == "P1").endingAssets == estimate && m.GetWindow(1, "AI", 30, 1)[0] == expectedLongBps, "live estimate matches settlement and chart remains unchanged");
            // 하락장 탐색기 손실 2.5배 + 누적 -50%(주가 +20% 상승) 강제 종료 검증
            {
                var squeezeUp = Enumerable.Range(0, 31).Select(d => 500 * d).ToArray(); // 하루 +5% 상승 (2.5배 숏 손실 -12.5%/일 -> 4일차 -50% 도달)
                var apply = typeof(MarketService).GetMethod("ApplyDrawnMarket", BindingFlags.Instance | BindingFlags.NonPublic);
                var sq = MarketService.CreateStockSystem(41); sq.BeginTurn(new RequestContext("SQ", 1, Protocol.Info), Players);
                apply.Invoke(sq, new object[] { "AI", squeezeUp, new int[31] });
                sq.BeginLiveTrading();
                OwnedAugments(sq, "P1").Add("DOWNTURN_EXPLORER");
                OwnedAugments(sq, "P2").Add("DOWNTURN_EXPLORER");
                Check(sq.SetPosition(new RequestContext("SQ", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = -10 }).Success, "P1 short 10 before squeeze");
                Check(sq.SetPosition(new RequestContext("SQ", 1, Protocol.Investment, "P2"), new ShareOrder { companyId = "AI", targetShares = -10 }).Success, "P2 short 10 before squeeze");
                sq.SimulateDay(); sq.SimulateDay(); // +10% 상승 -> 숏 2.5배 손실 -25% (생존)
                Check(sq.GetPortfolio("P1").holdings.Single(h => h.companyId == "AI").shortReturnBps == -2500, "shortReturnBps reflects 2.5x leveraged loss (-25%)");
                // P2는 -25%에서 조기 손절 청산 -> 손실 2.5배(-2500bps)가 그대로 확정되어야 함
                Check(sq.SetPosition(new RequestContext("SQ", 1, Protocol.Investment, "P2"), new ShareOrder { companyId = "AI", targetShares = 0 }).Success, "P2 early cover at -25%");
                sq.SimulateDay(); // day 3: +15% 상승 -> 숏 -37.5% (아직 생존)
                Check(sq.GetPortfolio("P1").holdings.Single(h => h.companyId == "AI").activeShares == -10 && !sq.GetPortfolio("P1").holdings.Single(h => h.companyId == "AI").shortLiquidated, "short survives at -37.5% (+15% rise)");
                sq.SimulateDay(); // day 4: +20% 상승 -> 2.5배 누적 -50% 강제 종료!
                var sqHold = sq.GetPortfolio("P1").holdings.Single(h => h.companyId == "AI");
                Check(sqHold.activeShares == 0 && sqHold.shortLiquidated, "short forcibly liquidated at -50% (+20% rise)");
                Check(sq.SetPosition(new RequestContext("SQ", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = -1 }).ErrorCode == "SHORT_LIQUIDATED", "re-shorting liquidated company is blocked for the turn");
                sq.LockPortfolios(); sq.SettleTurn(new RequestContext("SQ", 1, Protocol.Reveal));
                int p1Bps = sq.GetSettlementDetail(1).Single(p => p.playerId == "P1").companyProfits.Single(c => c.companyId == "AI").returnBps;
                int p2Bps = sq.GetSettlementDetail(1).Single(p => p.playerId == "P2").companyProfits.Single(c => c.companyId == "AI").returnBps;
                Check(p1Bps == -5000, "forced liquidation settles exact 2.5x loss at -50% (" + p1Bps + ")");
                Check(p2Bps == -2500, "early cover before liquidation retains exact 2.5x loss at -25% (" + p2Bps + ")");
            }
            Check(StockRules.Augments.All(id => StockRules.Description(id).Length > 0 && StockRules.Category(id).Length > 0)
                && StockRules.Augments.All(id => StockRules.Category(id) != "(공격)"), "all active augments are classified; no attack augment exists");
        }

        private static void SixTurns()
        {
            var h = new Harness(); var augmentationTurns = new List<int>();
            string firstAugment = null; var pastP1 = new List<string>();
            while (h.Room.Snapshot().phase != Protocol.Ended)
            {
                var s = h.Room.Snapshot();
                if (s.phase == Protocol.Info) {
                    if (s.turn == 1) firstAugment = h.Market.GetPortfolio("P1").augments.Single();
                    Check(Players.All(id => h.Market.GetPortfolio(id).augments.Length == (StockRules.IsAugmentTurn(s.turn) ? 1 : 0)),
                        "exactly this turn's augment is active; the swap turn plays with none (turn " + s.turn + ")");
                    Check(Players.All(id => h.Market.GetPortfolio(id).usedSlots == 0), "every information phase starts without previous holdings");
                    h.FinishInfo();
                }
                else if (s.phase == StockRules.AugmentPhase) {
                    augmentationTurns.Add(s.turn);
                    var offered = h.Market.GetPortfolio("P1");
                    Check(offered.augments.Length == 0, "last turn's augment is gone when a new turn starts (turn " + s.turn + ")");
                    if (s.turn == 2) Check(!offered.candidates.Contains(firstAugment), "turn two never offers the turn-one augment");
                    // 이미 고른 증강은 후보와 다시 뽑기 덱 어디에도 다시 나오지 않는다.
                    var p1 = h.Market.GetPortfolio("P1");
                    Check(!p1.candidates.Intersect(pastP1).Any(), "previously chosen augments are never offered again (turn " + s.turn + ")");
                    var tried = new HashSet<string>(p1.candidates);
                    for (int slot = 0; slot < p1.candidates.Length && !h.Market.GetPortfolio("P1").augmentRerollsExhausted; slot++) {
                        if (h.Market.GetPortfolio("P1").candidateRerolled[slot]) continue;
                        Check(h.Send(1, StockRules.Reroll, new CommandPayload { augmentId = h.Market.GetPortfolio("P1").candidates[slot] }).success, "reroll while fresh candidates remain (turn " + s.turn + ")");
                        tried.UnionWith(h.Market.GetPortfolio("P1").candidates);
                    }
                    Check(tried.Count == Math.Min(6, StockRules.Augments.Length - pastP1.Count) && !tried.Intersect(pastP1).Any(),
                        "rerolls never bring back a previously chosen augment (turn " + s.turn + ")");
                    var left = h.Market.GetPortfolio("P1");
                    if (left.augmentRerollsExhausted) {
                        string unused = left.candidates.Where((c, i) => !left.candidateRerolled[i]).FirstOrDefault();
                        if (unused != null) Check(h.Send(1, StockRules.Reroll, new CommandPayload { augmentId = unused }).errorCode == "NO_AUGMENT_CANDIDATES", "empty deck rejects rerolls (turn " + s.turn + ")");
                    }
                    h.Deadline();
                    pastP1.Add(h.Market.GetPortfolio("P1").augments.Single());
                }
                else if (s.phase == Protocol.Selection)
                {
                    if (s.turn == 1 && s.selectionIndex == 0 && s.currentPlayerId == "P1") { Check(h.Trade(1, "FOOD", 7).success, "first turn holding"); h.Send(1, StockRules.Pass); }
                    else h.Deadline();
                }
                else h.Deadline();
                Check(h.Room.Snapshot().turn <= 6, "never enters turn seven");
            }
            Check(augmentationTurns.SequenceEqual(new[] { 1, 2, 3, 4, 6 }), "augment selection every turn except the swap turn (5)");
            Check(pastP1.Distinct().Count() == 5, "five different augments over one game");
            Check(h.Market.GetPortfolio("P1").usedSlots == 0, "first-turn holdings never carry into later turns through timeouts");
            Check(h.Market.GetPortfolio("P1").augments.Length == 1, "timeout replaces the old augment with the current first candidate");
            Check(!h.Market.GetPortfolio("P1").augments.Contains(firstAugment), "first augment does not survive later replacements");
            var final = h.Room.DrainMessages().Last(d => d.Message.type == "SCOREBOARD").Message.scoreboard;
            Check(final.turn == 6 && final.gameComplete && !string.IsNullOrEmpty(final.winnerPlayerId), "server declares winner at turn six");
        }
        private static void ResetHoldings()
        {
            var m = MarketService.CreateStockSystem(19); m.BeginTurn(new RequestContext("RESET", 1, Protocol.Info), Players);
            OwnedAugments(m, "P1").Add("LONG_TERM");
            foreach (string player in Players.Take(2)) Check(m.TradeShares(new RequestContext("RESET", 1, Protocol.Selection, player),
                new[] { new ShareOrder { companyId = "AI", targetShares = 10 } }).Success, "previous turn can sell out a company");
            Check(m.SaveReservations(new RequestContext("RESET", 1, Protocol.Investment, "P1"), new[] {
                new Investment { companyId = "AI", intervals = Array.Empty<Interval>() } }).Success, "full-period holding has a saved plan");
            m.LockPortfolios();
            var board = m.SettleTurn(new RequestContext("RESET", 1, Protocol.Reveal));
            Check(m.GetPortfolio("P1").usedSlots == 10, "holdings remain available in the completed turn's result");
            m.BeginTurn(new RequestContext("RESET", 2, Protocol.Info), Players);
            foreach (string player in Players)
            {
                var p = m.GetPortfolio(player);
                Check(p.usedSlots == 0 && p.CashSlots == 30 && p.holdings.All(h => h.shares == 0), "each player starts with zero stocks and thirty BANK slots");
                Check(m.GetReservations(player).Length == 0 && p.draftSharesRemaining == 15, "old plans reset and purchase allowance is restored");
                Check(m.GetOwnInvestmentState(player).TotalAssets == board.rows.Single(r => r.playerId == player).totalAssets, "settled assets carry forward without discarding profit");
            }
            var market = m.GetShareMarket();
            Check(market.Where(c => c.companyId != "BANK").All(c => c.totalShares == 20 && c.owners.All(o => o.shares == 0 && o.reserved == 0)), "all company supply is available again");
            Check(market.Single(c => c.companyId == "BANK").owners.Sum(o => o.shares) == 0, "BANK supply starts unclaimed");
            Check(m.GetPortfolio("P1").augments.Length == 0 && m.InformationDiscount("P1") == 0, "augments only last for the turn they were picked in");
            Check(m.GetRevealedMarket(new RequestContext("RESET", 1, Protocol.Reveal)).Single(c => c.companyId == "AI").investments.Single(i => i.playerId == "P1").shares == 10,
                "reset never rewrites the previous turn's public trade history");
            Check(m.TradeShares(new RequestContext("RESET", 2, Protocol.Selection, "P3"), new[] { new ShareOrder { companyId = "AI", targetShares = 10 } }).Success,
                "a different player can purchase the previously sold-out stock");
        }
        private static void Copies()
        {
            var h = new Harness(); h.Room.DrainMessages();
            var s = h.Room.Snapshot(); var copy = DtoCopy.Copy(s); copy.shareMarket[0].owners[0].shares = 999;
            Check(h.Room.Snapshot().shareMarket[0].owners[0].shares == 0, "public share snapshots cannot mutate the ledger");
            var p = h.Market.GetPortfolio("P1"); p.holdings[0].shares = 123;
            Check(h.Market.GetPortfolio("P1").usedSlots == 0, "private portfolio copies isolated");
            bool rejected = false;
            try { BlackWhale.Network.RequestJsonValidator.Validate("{\"command\":{\"payload\":{\"shareOrders\":[{\"companyId\":\"AI\",\"targetShares\":1.5}]}}}"); } catch (FormatException) { rejected = true; }
            Check(rejected, "share count cannot be fractional or coerced by JSON decoding");
            Check(StockRules.Augments.Length == 8 && StockRules.Augments.Contains("MAJOR_SHAREHOLDER")
                && !StockRules.Augments.Contains("BIO_RESEARCH") && !StockRules.Augments.Contains("SPACE_PIONEER") && !StockRules.Augments.Contains("CONCENTRATION")
                && StockRules.Augments.All(id => StockRules.Description(id).Length > 0), "all eight augments defined and classified");
        }
        private static void HiddenLossControl()
        {
            var library = StockPatternLibrary.CreateDefault(); library.patterns.Clear();
            foreach (string company in InvestmentRules.CompanyIds) library.volatility.SetDailyLimitBps(company, 1001);
            var line = CustomStockPattern.Preset("AI", 0); line.isBasePattern = true; line.baseShape = BasePatternShape.Authored;
            line.startDay = 22; line.vertices = new List<double> { 0, 1, 0, 1, 0, 1, 0, 0, 1 };
            line.segmentDays = Enumerable.Repeat(1, 8).ToList(); library.patterns.Add(line);
            // Exactly +/-1000 bps per moving day, with day 29 flat.
            // B안: 1~25일 손익은 불변, 26~30일 hidden 구간 합산 손익만 따로 평가(순손실 0.5배, 순수익 2배).
            var cases = new[] {
                new[] { 22, 25, 1000, 1000 }, new[] { 26, 26, -500, -1000 },
                new[] { 27, 27, 2000, 1000 }, new[] { 28, 28, -500, -1000 },
                new[] { 29, 29, 0, 0 }, new[] { 30, 30, 2000, 1000 },
                new[] { 26, 28, -500, -1000 }, new[] { 22, 28, 500, 0 },
                new[] { 27, 30, 2000, 1000 },
                new[] { 26, 30, 0, 0 }, new[] { 22, 30, 1000, 1000 }
            };
            foreach (bool live in new[] { false, true })
            foreach (var sample in cases)
            {
                var market = MarketService.CreateStockSystem(41, library);
                market.BeginTurn(new RequestContext("H", 1, Protocol.Info), Players);
                OwnedAugments(market, "P1").Add("HIDDEN_LOSS_CONTROL");
                if (live)
                {
                    market.BeginLiveTrading();
                    foreach (string player in Players.Take(2))
                        Check(market.SetPosition(new RequestContext("H", 1, Protocol.Investment, player),
                            new ShareOrder { companyId = "BANK", targetShares = 10 }).Success, "explicit live BANK holding up to 10 shares");
                    for (int day = 1; day <= 30; day++)
                    {
                        if (day == sample[0] || day == sample[1] + 1)
                            foreach (string player in Players.Take(2))
                                Check(market.SetPosition(new RequestContext("H", 1, Protocol.Investment, player), new ShareOrder {
                                    companyId = "AI", targetShares = day == sample[0] ? 10 : 0 }).Success, "hidden live position setup");
                        market.SimulateDay();
                    }
                }
                else foreach (string player in Players.Take(2))
                {
                    Check(market.SaveReservations(new RequestContext("H", 1, Protocol.Info, player), new[] { new Investment {
                        companyId = "AI", intervals = new[] { new Interval { entryDay = sample[0], exitDay = sample[1] } } } }).Success, "hidden reservation setup");
                    Check(market.TradeShares(new RequestContext("H", 1, Protocol.Selection, player), new[] {
                        new ShareOrder { companyId = "AI", targetShares = 10 } }).Success, "hidden share setup");
                }
                market.LockPortfolios(); market.SettleTurn(new RequestContext("H", 1, Protocol.Reveal));
                var detail = market.GetSettlementDetail(1);
                foreach (string player in Players.Take(2))
                {
                    int expected = sample[player == "P1" ? 2 : 3];
                    var profit = detail.Single(p => p.playerId == player).companyProfits.Single(p => p.companyId == "AI");
                    Check(profit.returnBps == expected, "only held hidden days change: losses to 0.5x, gains to 2x, prelude unchanged");
                    Check(profit.profit == (long)Math.Round((decimal)market.GetTurnStartAssets(player) * 10 / 30 * expected / 10000, MidpointRounding.AwayFromZero), "hidden return settles against the ten held slots");
                    Check(market.GetRevealedMarket(new RequestContext("H", 1, Protocol.Reveal)).Single(c => c.companyId == "AI")
                        .investments.Single(p => p.playerId == player).returnBps == expected, "revealed returns match hidden-adjusted settlement");
                }
                var protectedBank = detail.Single(p => p.playerId == "P1").companyProfits.Single(p => p.companyId == "BANK");
                var ordinaryBank = detail.Single(p => p.playerId == "P2").companyProfits.Single(p => p.companyId == "BANK");
                if (!live)
                    Check(protectedBank.returnBps == ordinaryBank.returnBps && protectedBank.profit == ordinaryBank.profit, "implicit idle BANK slots in draft mode stay untouched");
                Check(market.GetWindow(1, "AI", 25, 6).SequenceEqual(new[] { 1000, 0, 1000, 0, 0, 1000 }), "augment never modifies the shared hidden chart");
            }
        }
        private static void Effects()
        {
            var m = MarketService.CreateStockSystem(19); m.BeginTurn(new RequestContext("E", 1, Protocol.Info), Players); m.BeginLiveTrading();
            OwnedAugments(m, "P1").Add("MAJOR_SHAREHOLDER");
            Func<string, string, int, RuleResult> trade = (player, company, count) => m.SetPosition(new RequestContext("E", 1, Protocol.Investment, player), new ShareOrder { companyId = company, targetShares = count });
            Check(trade("P1", "AI", 15).Success && trade("P1", "FOOD", 15).Success, "major shareholder permits 15 shares for every non-BANK company within thirty slots");
            Check(trade("P1", "AI", 16).ErrorCode == "SHARE_LIMIT" && trade("P2", "AI", 6).ErrorCode == "INSUFFICIENT_SHARES", "personal and total supply bounds remain atomic");
            var portfolio = m.GetPortfolio("P1");
            Check(portfolio.LimitFor("AI") == 15 && portfolio.LimitFor("BIO") == 15 && portfolio.LimitFor("FOOD") == 15, "major shareholder expands every company limit to 15");
            // 대주주 10주 초과분(11~15주 중 초과 1~5주) 양수 수익만 2.5배 검증 (10주 이하는 1배, 손실 미증폭)
            foreach (bool loss in new[] { false, true })
            foreach (int shares in new[] { 10, 11, 15 })
            {
                var library = StockPatternLibrary.CreateDefault(); library.patterns.Clear();
                var line = CustomStockPattern.Preset("AI", 0); line.isBasePattern = true; line.baseShape = BasePatternShape.Authored;
                line.vertices = new List<double> { 0, loss ? -1 : 1 }; line.segmentDays = new List<int> { 30 }; line.amplitudeBps = 2000; line.startDay = 0; library.patterns.Add(line);
                var ms = MarketService.CreateStockSystem(41, library); ms.BeginTurn(new RequestContext("MS", 1, Protocol.Info), Players); ms.BeginLiveTrading();
                OwnedAugments(ms, "P1").Add("MAJOR_SHAREHOLDER");
                Check(ms.SetPosition(new RequestContext("MS", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = shares }).Success, "major shareholder entry");
                Check(ms.SetPosition(new RequestContext("MS", 1, Protocol.Investment, "P2"), new ShareOrder { companyId = "AI", targetShares = 5 }).Success, "baseline entry");
                ms.LockPortfolios(); ms.SettleTurn(new RequestContext("MS", 1, Protocol.Reveal));
                var detail = ms.GetSettlementDetail(1);
                int boosted = detail.Single(p => p.playerId == "P1").companyProfits.Single(c => c.companyId == "AI").returnBps;
                int normal = detail.Single(p => p.playerId == "P2").companyProfits.Single(c => c.companyId == "AI").returnBps;
                int excess = Math.Max(0, shares - StockRules.PersonalLimit);
                int expected = excess > 0 && !loss
                    ? (int)Math.Round(normal * (shares + excess * (StockRules.MajorExcessMultiplier - 1m)) / shares)
                    : normal;
                Check(Math.Abs(boosted - expected) <= 2, "major shareholder applies 4x only to excess shares above 10 (2x overall at 15 shares: " + boosted + " vs " + expected + ")");
            }
            // 대주주 부분 매도 검증: 1~10일 11주(+10%, 초과 1주만 4배), 11~30일 5주(+20%, 1배)
            {
                var exactUp = Enumerable.Range(0, 31).Select(d => 3000 * d / 30).ToArray();
                var apply = typeof(MarketService).GetMethod("ApplyDrawnMarket", BindingFlags.Instance | BindingFlags.NonPublic);
                var ms = MarketService.CreateStockSystem(41); ms.BeginTurn(new RequestContext("MP", 1, Protocol.Info), Players);
                apply.Invoke(ms, new object[] { "AI", exactUp, new int[31] });
                ms.BeginLiveTrading();
                OwnedAugments(ms, "P1").Add("MAJOR_SHAREHOLDER");
                Check(ms.SetPosition(new RequestContext("MP", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = 11 }).Success, "buy 11");
                Check(ms.GetPortfolio("P1").holdings.Single(h => h.companyId == "AI").majorShareholderReady, "ready at 11 shares");
                for (int d = 0; d < 10; d++) ms.SimulateDay();
                Check(ms.SetPosition(new RequestContext("MP", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = 5 }).Success, "reduce to 5");
                Check(!ms.GetPortfolio("P1").holdings.Single(h => h.companyId == "AI").majorShareholderReady, "not ready below 11 shares");
                ms.LockPortfolios(); ms.SettleTurn(new RequestContext("MP", 1, Protocol.Reveal));
                // 1~10일: 기본 1.1칸 + 초과 1주 보너스 0.30칸 = 1.40칸, 11~30일: 5주 * 0.20 = 1.0칸 => 총 2.40칸 / 11주 = 2182bps
                Check(ms.GetPortfolio("P1").holdings.Single(h => h.companyId == "AI").estimatedAugmentBonus > 0, "live estimatedAugmentBonus includes MAJOR_SHAREHOLDER bonus");
                int partialBps = ms.GetSettlementDetail(1).Single(p => p.playerId == "P1").companyProfits.Single(c => c.companyId == "AI").returnBps;
                Check(Math.Abs(partialBps - 2182) <= 2, "major shareholder boosts only excess shares on 11+ days (" + partialBps + ")");
            }
            var info = new SharedInformationService(m); info.GrantTurnCoins(new RequestContext("E", 1, Protocol.Info), Players); info.PrepareRandomInformation(new RequestContext("E", 1, Protocol.Info));
            int before = info.GetCoins("E", "P1");
            Check(!StockRules.Augments.Contains("ANALYST") && !StockRules.Augments.Contains("CASH_INTEREST") && !StockRules.Augments.Contains("CONCENTRATION"), "removed augments never enter the pool");
            m.LockPortfolios(); m.SettleTurn(new RequestContext("E", 1, Protocol.Reveal)); m.BeginTurn(new RequestContext("E", 2, Protocol.Info), Players);
            info.GrantTurnCoins(new RequestContext("E", 2, Protocol.Info), Players);
            Check(info.GetCoins("E", "P1") == before + 15, "only the ordinary turn coin grant remains");
            OwnedAugments(m, "P3").Add("HIDDEN_LOSS_CONTROL");
            Check(m.AnalysisWindows("P3").Length == 0, "hidden loss control grants no free company information");
            foreach (bool loss in new[] { false, true })
            foreach (int days in new[] { 9, 10, 15 })
            {
                var library = StockPatternLibrary.CreateDefault(); library.patterns.Clear();
                var line = CustomStockPattern.Preset("AI", 0); line.isBasePattern = true; line.baseShape = BasePatternShape.Authored;
                line.vertices = new List<double> { 0, loss ? -1 : 1 }; line.segmentDays = new List<int> { 30 }; line.amplitudeBps = 3000; line.startDay = 0; library.patterns.Add(line);
                var holding = MarketService.CreateStockSystem(41, library); holding.BeginTurn(new RequestContext("L", 1, Protocol.Info), Players); holding.BeginLiveTrading();
                OwnedAugments(holding, "P1").Add("LONG_TERM");
                foreach (string player in Players.Take(2))
                    Check(holding.SetPosition(new RequestContext("L", 1, Protocol.Investment, player), new ShareOrder { companyId = "AI", targetShares = 10 }).Success, "continuous holding entry");
                for (int d = 0; d < days; d++) holding.SimulateDay();
                foreach (string player in Players.Take(2))
                    Check(holding.SetPosition(new RequestContext("L", 1, Protocol.Investment, player), new ShareOrder { companyId = "AI", targetShares = 0 }).Success, "continuous holding exit");
                holding.LockPortfolios(); holding.SettleTurn(new RequestContext("L", 1, Protocol.Reveal));
                var detail = holding.GetSettlementDetail(1);
                int boosted = detail.Single(p => p.playerId == "P1").companyProfits.Single(p => p.companyId == "AI").returnBps;
                int normal = detail.Single(p => p.playerId == "P2").companyProfits.Single(p => p.companyId == "AI").returnBps;
                Check(boosted == (days >= 10 && !loss ? normal * 2 : normal), "cumulative ten-day threshold doubles gains without amplifying losses");
                Check(holding.GetRevealedMarket(new RequestContext("L", 1, Protocol.Reveal)).Single(c => c.companyId == "AI")
                    .investments.Single(p => p.playerId == "P1").returnBps == boosted, "revealed company summary includes the same augment return as settlement");
            }
            // 장기 투자 재매수 리셋 + 분할 매수 앞 단타 수익 누수 차단 검증
            {
                var exactUp = Enumerable.Range(0, 31).Select(d => 3000 * d / 30).ToArray();
                var apply = typeof(MarketService).GetMethod("ApplyDrawnMarket", BindingFlags.Instance | BindingFlags.NonPublic);
                var lt = MarketService.CreateStockSystem(41); lt.BeginTurn(new RequestContext("LR", 1, Protocol.Info), Players);
                apply.Invoke(lt, new object[] { "AI", exactUp, new int[31] });
                lt.BeginLiveTrading();
                OwnedAugments(lt, "P1").Add("LONG_TERM");
                Check(lt.SetPosition(new RequestContext("LR", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = 10 }).Success, "lt session 1 buy");
                for (int d = 0; d < 10; d++) lt.SimulateDay();
                Check(lt.SetPosition(new RequestContext("LR", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = 0 }).Success, "lt session 1 sell all");
                Check(lt.SetPosition(new RequestContext("LR", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = 1 }).Success, "lt rebuy 1 share");
                Check(lt.GetPortfolio("P1").holdings.Single(h => h.companyId == "AI").heldDays == 0, "rebuying after full sell resets LONG_TERM heldDays to 0");
                for (int d = 0; d < 5; d++) lt.SimulateDay();
                Check(lt.SetPosition(new RequestContext("LR", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = 0 }).Success, "lt session 2 sell");
                lt.LockPortfolios(); lt.SettleTurn(new RequestContext("LR", 1, Protocol.Reveal));
                int ltBps = lt.GetSettlementDetail(1).Single(p => p.playerId == "P1").companyProfits.Single(c => c.companyId == "AI").returnBps;
                Check(Math.Abs(ltBps - 2050) <= 2, "rebuy session after full sell does not inherit LONG_TERM 2x (" + ltBps + ")");

                // 장기 투자의 힘 최대 2개 기업 제한 검증 (3기업 동시 10일 보유 + 순차 청산해도 3번째 기업은 1배)
                var lt2 = MarketService.CreateStockSystem(41); lt2.BeginTurn(new RequestContext("LT2", 1, Protocol.Info), Players);
                foreach (string co in new[] { "AI", "BIO", "FOOD" })
                    apply.Invoke(lt2, new object[] { co, exactUp, new int[31] });
                lt2.BeginLiveTrading();
                OwnedAugments(lt2, "P1").Add("LONG_TERM");
                foreach (string pl in new[] { "P1", "P2" })
                {
                    Check(lt2.SetPosition(new RequestContext("LT2", 1, Protocol.Investment, pl), new ShareOrder { companyId = "AI", targetShares = 5 }).Success, "lt2 AI " + pl);
                    Check(lt2.SetPosition(new RequestContext("LT2", 1, Protocol.Investment, pl), new ShareOrder { companyId = "BIO", targetShares = 4 }).Success, "lt2 BIO " + pl);
                    Check(lt2.SetPosition(new RequestContext("LT2", 1, Protocol.Investment, pl), new ShareOrder { companyId = "FOOD", targetShares = 3 }).Success, "lt2 FOOD " + pl);
                }
                for (int d = 0; d < 10; d++) lt2.SimulateDay();
                var p1Lt2 = lt2.GetPortfolio("P1");
                Check(p1Lt2.holdings.Single(h => h.companyId == "AI").longTermReady
                    && p1Lt2.holdings.Single(h => h.companyId == "BIO").longTermReady
                    && !p1Lt2.holdings.Single(h => h.companyId == "FOOD").longTermReady, "LONG_TERM applies to at most 2 companies simultaneously");
                // AI, BIO 순차 전량 청산 후에도 FOOD는 3번째 기업이므로 2배 적용 불가
                foreach (string pl in new[] { "P1", "P2" })
                {
                    Check(lt2.SetPosition(new RequestContext("LT2", 1, Protocol.Investment, pl), new ShareOrder { companyId = "AI", targetShares = 0 }).Success, "sell AI " + pl);
                    Check(lt2.SetPosition(new RequestContext("LT2", 1, Protocol.Investment, pl), new ShareOrder { companyId = "BIO", targetShares = 0 }).Success, "sell BIO " + pl);
                }
                Check(!lt2.GetPortfolio("P1").holdings.Single(h => h.companyId == "FOOD").longTermReady, "third company stays ineligible after 2 companies already realized LONG_TERM");
                lt2.LockPortfolios(); lt2.SettleTurn(new RequestContext("LT2", 1, Protocol.Reveal));
                var lt2P1 = lt2.GetSettlementDetail(1).Single(p => p.playerId == "P1").companyProfits;
                var lt2P2 = lt2.GetSettlementDetail(1).Single(p => p.playerId == "P2").companyProfits;
                int aiBase = lt2P2.Single(c => c.companyId == "AI").returnBps;
                int bioBase = lt2P2.Single(c => c.companyId == "BIO").returnBps;
                int foodBase = lt2P2.Single(c => c.companyId == "FOOD").returnBps;
                Check(aiBase > 0 && bioBase > 0 && foodBase == 3000, "baseline positive returns for AI/BIO/FOOD (" + aiBase + "," + bioBase + "," + foodBase + ")");
                Check(lt2P1.Single(c => c.companyId == "AI").returnBps == aiBase * 2
                    && lt2P1.Single(c => c.companyId == "BIO").returnBps == bioBase * 2, "top 2 companies receive LONG_TERM 2x");
                Check(lt2P1.Single(c => c.companyId == "FOOD").returnBps == foodBase, "third company receives plain 1x return (not 2x)");

                var sb = MarketService.CreateStockSystem(41); sb.BeginTurn(new RequestContext("SB", 1, Protocol.Info), Players);
                apply.Invoke(sb, new object[] { "AI", exactUp, new int[31] });
                sb.BeginLiveTrading();
                OwnedAugments(sb, "P1").Add("STEADY_BUY");
                Check(sb.SetPosition(new RequestContext("SB", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = 10 }).Success, "pre-session swing buy");
                for (int d = 0; d < 5; d++) sb.SimulateDay();
                Check(sb.SetPosition(new RequestContext("SB", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = 0 }).Success, "pre-session swing sell");
                Check(sb.SetPosition(new RequestContext("SB", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = 1 }).Success, "steady buy day 1");
                sb.SimulateDay();
                Check(sb.SetPosition(new RequestContext("SB", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = 2 }).Success, "steady buy day 2");
                sb.SimulateDay();
                Check(!sb.GetPortfolio("P1").holdings.Single(h => h.companyId == "AI").steadyBuyReady, "2 buy days is not enough for STEADY_BUY (requires 3)");
                Check(sb.SetPosition(new RequestContext("SB", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = 3 }).Success, "steady buy day 3");
                for (int d = 0; d < 12; d++) sb.SimulateDay(); // 총 14일 보유
                Check(!sb.GetPortfolio("P1").holdings.Single(h => h.companyId == "AI").steadyBuyReady, "14 held days is not enough for STEADY_BUY (requires 15)");
                sb.SimulateDay(); // 15일차 충족
                Check(sb.GetPortfolio("P1").holdings.Single(h => h.companyId == "AI").steadyBuyReady, "3 buy days + 15 held days activates STEADY_BUY");
                Check(sb.SetPosition(new RequestContext("SB", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = 0 }).Success, "steady buy exit");
                sb.LockPortfolios(); sb.SettleTurn(new RequestContext("SB", 1, Protocol.Reveal));
                int sbBps = sb.GetSettlementDetail(1).Single(p => p.playerId == "P1").companyProfits.Single(c => c.companyId == "AI").returnBps;
                // 앞 스윙 0.50 + 새 세션 0.42 * 3 = 1.76 / 10주 = 1760bps
                Check(Math.Abs(sbBps - 1760) <= 2, "STEADY_BUY multiplies only its own holding session, not earlier swing trades (" + sbBps + ")");

                // 끝까지 보유 상위 1기업 한정 4배 + 미충족/실격 고수량 종목에 밀리지 않음 검증
                var hte = MarketService.CreateStockSystem(41); hte.BeginTurn(new RequestContext("HTE", 1, Protocol.Info), Players);
                apply.Invoke(hte, new object[] { "AI", exactUp, new int[31] });
                apply.Invoke(hte, new object[] { "BIO", exactUp, new int[31] });
                apply.Invoke(hte, new object[] { "FOOD", exactUp, new int[31] });
                hte.BeginLiveTrading();
                OwnedAugments(hte, "P1").Add("HOLD_TO_END");
                foreach (string pl in new[] { "P1", "P2" })
                {
                    Check(hte.SetPosition(new RequestContext("HTE", 1, Protocol.Investment, pl), new ShareOrder { companyId = "AI", targetShares = 8 }).Success, "hte AI " + pl);
                    Check(hte.SetPosition(new RequestContext("HTE", 1, Protocol.Investment, pl), new ShareOrder { companyId = "BIO", targetShares = 5 }).Success, "hte BIO " + pl);
                }
                for (int d = 0; d < 25; d++) hte.SimulateDay();
                // 25일차에 FOOD를 10주(AI보다 많지만 5일만 보유) 매수해도, 30일 완주한 AI가 밀리지 않고 4배를 받아야 함
                foreach (string pl in new[] { "P1", "P2" })
                    Check(hte.SetPosition(new RequestContext("HTE", 1, Protocol.Investment, pl), new ShareOrder { companyId = "FOOD", targetShares = 10 }).Success, "hte late FOOD " + pl);
                hte.LockPortfolios(); hte.SettleTurn(new RequestContext("HTE", 1, Protocol.Reveal));
                var hteHold = hte.GetPortfolio("P1").holdings;
                Check(hteHold.Single(h => h.companyId == "AI").holdToEndReady
                    && !hteHold.Single(h => h.companyId == "BIO").holdToEndReady
                    && !hteHold.Single(h => h.companyId == "FOOD").holdToEndReady, "HOLD_TO_END picks qualified top 1 company over late-bought higher-share stock");
                var hteP1 = hte.GetSettlementDetail(1).Single(p => p.playerId == "P1").companyProfits;
                var hteP2 = hte.GetSettlementDetail(1).Single(p => p.playerId == "P2").companyProfits;
                int hteAiBase = hteP2.Single(c => c.companyId == "AI").returnBps;
                int hteBioBase = hteP2.Single(c => c.companyId == "BIO").returnBps;
                Check(hteAiBase > 0 && hteBioBase > 0, "HOLD_TO_END baseline positive (" + hteAiBase + "," + hteBioBase + ")");
                Check(hteP1.Single(c => c.companyId == "AI").returnBps == hteAiBase * 4, "qualified top 1 company gets HOLD_TO_END 4x");
                Check(hteP1.Single(c => c.companyId == "BIO").returnBps == hteBioBase, "second company gets plain 1x under HOLD_TO_END");

                // 분할 매수 최대 2기업 제한 검증 (3기업 모두 3회 매수+15일 보유 후 순차 청산해도 3번째 기업은 1배)
                var sbCap = MarketService.CreateStockSystem(41); sbCap.BeginTurn(new RequestContext("SBC", 1, Protocol.Info), Players);
                foreach (string co in new[] { "AI", "BIO", "FOOD" })
                    apply.Invoke(sbCap, new object[] { co, exactUp, new int[31] });
                sbCap.BeginLiveTrading();
                OwnedAugments(sbCap, "P1").Add("STEADY_BUY");
                for (int buy = 1; buy <= 3; buy++)
                {
                    foreach (string pl in new[] { "P1", "P2" })
                    {
                        Check(sbCap.SetPosition(new RequestContext("SBC", 1, Protocol.Investment, pl), new ShareOrder { companyId = "AI", targetShares = buy + 2 }).Success, "sbc AI " + buy);
                        Check(sbCap.SetPosition(new RequestContext("SBC", 1, Protocol.Investment, pl), new ShareOrder { companyId = "BIO", targetShares = buy + 1 }).Success, "sbc BIO " + buy);
                        Check(sbCap.SetPosition(new RequestContext("SBC", 1, Protocol.Investment, pl), new ShareOrder { companyId = "FOOD", targetShares = buy }).Success, "sbc FOOD " + buy);
                    }
                    sbCap.SimulateDay();
                }
                for (int d = 0; d < 12; d++) sbCap.SimulateDay(); // 총 15일 보유
                var sbCapHold = sbCap.GetPortfolio("P1").holdings;
                Check(sbCapHold.Single(h => h.companyId == "AI").steadyBuyReady
                    && sbCapHold.Single(h => h.companyId == "BIO").steadyBuyReady
                    && !sbCapHold.Single(h => h.companyId == "FOOD").steadyBuyReady, "STEADY_BUY activates on at most 2 companies");
                foreach (string pl in new[] { "P1", "P2" })
                {
                    Check(sbCap.SetPosition(new RequestContext("SBC", 1, Protocol.Investment, pl), new ShareOrder { companyId = "AI", targetShares = 0 }).Success, "sbc sell AI");
                    Check(sbCap.SetPosition(new RequestContext("SBC", 1, Protocol.Investment, pl), new ShareOrder { companyId = "BIO", targetShares = 0 }).Success, "sbc sell BIO");
                }
                Check(!sbCap.GetPortfolio("P1").holdings.Single(h => h.companyId == "FOOD").steadyBuyReady, "third company cannot exploit sequential sell under STEADY_BUY");
                sbCap.LockPortfolios(); sbCap.SettleTurn(new RequestContext("SBC", 1, Protocol.Reveal));
                var sbcP1 = sbCap.GetSettlementDetail(1).Single(p => p.playerId == "P1").companyProfits;
                var sbcP2 = sbCap.GetSettlementDetail(1).Single(p => p.playerId == "P2").companyProfits;
                Check(sbcP1.Single(c => c.companyId == "AI").returnBps == sbcP2.Single(c => c.companyId == "AI").returnBps * 3
                    && sbcP1.Single(c => c.companyId == "BIO").returnBps == sbcP2.Single(c => c.companyId == "BIO").returnBps * 3
                    && sbcP1.Single(c => c.companyId == "FOOD").returnBps == sbcP2.Single(c => c.companyId == "FOOD").returnBps, "STEADY_BUY 3x applies strictly to 2 companies per turn");

                // 손실 종목이 수익 종목의 끝까지 보유(1기업 한정) 슬롯을 뺏지 않도록 검증
                var hteLoss = MarketService.CreateStockSystem(41); hteLoss.BeginTurn(new RequestContext("HTL", 1, Protocol.Info), Players);
                var exactDown = Enumerable.Range(0, 31).Select(d => -1500 * d / 30).ToArray();
                apply.Invoke(hteLoss, new object[] { "AI", exactDown, new int[31] });
                apply.Invoke(hteLoss, new object[] { "SPACE", exactUp, new int[31] });
                hteLoss.BeginLiveTrading();
                OwnedAugments(hteLoss, "P1").Add("HOLD_TO_END");
                foreach (string pl in new[] { "P1", "P2" })
                {
                    Check(hteLoss.SetPosition(new RequestContext("HTL", 1, Protocol.Investment, pl), new ShareOrder { companyId = "AI", targetShares = 10 }).Success, "htl AI " + pl);
                    Check(hteLoss.SetPosition(new RequestContext("HTL", 1, Protocol.Investment, pl), new ShareOrder { companyId = "SPACE", targetShares = 10 }).Success, "htl SPACE " + pl);
                }
                hteLoss.LockPortfolios(); hteLoss.SettleTurn(new RequestContext("HTL", 1, Protocol.Reveal));
                var htlP1 = hteLoss.GetSettlementDetail(1).Single(p => p.playerId == "P1").companyProfits;
                var htlP2 = hteLoss.GetSettlementDetail(1).Single(p => p.playerId == "P2").companyProfits;
                Check(htlP1.Single(c => c.companyId == "SPACE").returnBps == htlP2.Single(c => c.companyId == "SPACE").returnBps * 4, "profitable SPACE receives HOLD_TO_END 4x instead of losing AI stealing the slot");

                // 채팅 서로게이트 절단 크래시 방지 + 일시정지 차단 검증
                var chatRoom = new Harness();
                string emoji39 = new string('a', 39) + "\U0001F600";
                Check(chatRoom.Send(1, "SEND_CHAT", new CommandPayload { chatText = emoji39 }).success, "chat with surrogate pair across 40-char boundary succeeds");
                var chatMsg = chatRoom.Room.DrainMessages().Last(x => x.Message.type == "CHAT_MESSAGE").Message.chat;
                var strictUtf8 = new System.Text.UTF8Encoding(false, true);
                Check(strictUtf8.GetBytes(chatMsg.text).Length == 39 && chatMsg.text == new string('a', 39), "surrogate pair is never split into an invalid lone surrogate");
                Check(chatRoom.Room.SetPaused(true), "pause room");
                Check(chatRoom.Send(1, "SEND_CHAT", new CommandPayload { chatText = "paused" }).errorCode == ErrorCodes.GamePaused, "chat is rejected while paused");
            }
            // 위험 분산: 1기업만 사도 손실 50% 고정 완화, 3기업+ 동시 보유 유지 일수에 따라 양수 +20% -> +30% -> +50%
            {
                var downPath = Enumerable.Range(0, 31).Select(d => -2000 * d / 30).ToArray();
                var upPath = Enumerable.Range(0, 31).Select(d => 3000 * d / 30).ToArray();
                Action<MarketService> applyLines = svc => {
                    var apply = typeof(MarketService).GetMethod("ApplyDrawnMarket", BindingFlags.Instance | BindingFlags.NonPublic);
                    apply.Invoke(svc, new object[] { "AI", downPath, new int[31] });
                    apply.Invoke(svc, new object[] { "FOOD", upPath, new int[31] });
                    apply.Invoke(svc, new object[] { "AUTO", upPath, new int[31] });
                };
                // 1개 기업 손실 40% 완화
                var single = MarketService.CreateStockSystem(42); single.BeginTurn(new RequestContext("D1", 1, Protocol.Info), Players); applyLines(single); single.BeginLiveTrading();
                OwnedAugments(single, "P1").Add("DIVERSIFY");
                Check(single.SetPosition(new RequestContext("D1", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = 5 }).Success, "single holding diversify");
                single.LockPortfolios(); single.SettleTurn(new RequestContext("D1", 1, Protocol.Reveal));
                int rawLoss = single.GetWindow(1, "AI", 30, 1)[0];
                Check(rawLoss == -2000 && single.GetSettlementDetail(1).Single(p => p.playerId == "P1").companyProfits.Single(c => c.companyId == "AI").returnBps == rawLoss * 60 / 100, "even a single company gets fixed 40% loss reduction");
                // 1주 꼼수 차단: 3기업 보유라도 3주 미만(AI 10주, FOOD 1주, AUTO 2주)이면 diversifyDays 미증가
                {
                    var cheese = MarketService.CreateStockSystem(42); cheese.BeginTurn(new RequestContext("DC", 1, Protocol.Info), Players); applyLines(cheese); cheese.BeginLiveTrading();
                    OwnedAugments(cheese, "P1").Add("DIVERSIFY");
                    Check(cheese.SetPosition(new RequestContext("DC", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AI", targetShares = 10 }).Success, "cheese main");
                    Check(cheese.SetPosition(new RequestContext("DC", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "FOOD", targetShares = 1 }).Success, "cheese dummy 1");
                    Check(cheese.SetPosition(new RequestContext("DC", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = "AUTO", targetShares = 2 }).Success, "cheese dummy 2");
                    for (int d = 0; d < 10; d++) cheese.SimulateDay();
                    Check(cheese.GetPortfolio("P1").diversifyDays == 0, "companies under 3 shares do not count toward diversify days");
                }
                // 3기업 각 3주+ 보유: 7일(미달 0%), 8일(달성 +50%)
                foreach (var pair in new[] { new[] { 7, 0 }, new[] { 8, 50 } }) {
                    int holdDays = pair[0], bonusPct = pair[1];
                    var multi = MarketService.CreateStockSystem(42); multi.BeginTurn(new RequestContext("DM", 1, Protocol.Info), Players); applyLines(multi); multi.BeginLiveTrading();
                    OwnedAugments(multi, "P1").Add("DIVERSIFY");
                    foreach (string co in new[] { "AI", "FOOD", "AUTO" })
                        Check(multi.SetPosition(new RequestContext("DM", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = co, targetShares = 3 }).Success, "3-company diversify setup");
                    for (int d = 0; d < holdDays; d++) multi.SimulateDay();
                    foreach (string co in new[] { "AI", "FOOD", "AUTO" })
                        Check(multi.SetPosition(new RequestContext("DM", 1, Protocol.Investment, "P1"), new ShareOrder { companyId = co, targetShares = 0 }).Success, "exit after target days");
                    Check(multi.GetPortfolio("P1").diversifyDays == holdDays, "diversify days tracked accurately");
                    multi.LockPortfolios(); multi.SettleTurn(new RequestContext("DM", 1, Protocol.Reveal));
                    int rawGain = multi.GetWindow(1, "FOOD", holdDays, 1)[0];
                    int foodBps = multi.GetSettlementDetail(1).Single(p => p.playerId == "P1").companyProfits.Single(c => c.companyId == "FOOD").returnBps;
                    Check(rawGain > 0 && foodBps == rawGain * (100 + bonusPct) / 100, "diversify 3+ companies (3+ shares each) grants " + bonusPct + "% bonus at day " + holdDays);
                }
            }
        }

        private static void LobbyKick()
        {
            var clock = new TestClock();
            var market = MarketService.CreateStockSystem(31);
            var room = new GameRoom("KICK", market, new SharedInformationService(market), clock, fixedOrderForFixture: true);
            Check(room.Join("c1", "Host") == "", "host joins");
            Check(room.Join("c2", "GuestA") == "", "guest A joins");
            Check(room.Join("c3", "BotB") == "", "bot B joins");
            Check(room.RegisterLocalBot("P3"), "register bot B");

            Check(!room.KickLobbyPlayer("P1", out _), "host cannot kick self");
            Check(!room.KickLobbyPlayer("P4", out _), "cannot kick empty seat");
            Check(room.KickLobbyPlayer("P2", out string kickedConn) && kickedConn == "c2", "host kicks guest A and receives connection id");
            Check(room.Snapshot().players.All(p => p.playerId != "P2") && room.Snapshot().players.Length == 2, "kicked guest is removed from lobby roster");
            Check(room.Join("c5", "GuestC") == "" && room.PlayerForConnection("c5") == "P2", "freed seat can be joined immediately");
            Check(room.KickLobbyPlayer("P3", out string kickedBotConn) && kickedBotConn == "c3", "host can also kick a lobby bot");
            Check(room.Join("c6", "GuestD") == "" && room.Join("c7", "GuestE") == "", "fill lobby to 4");
            int seq = 0;
            foreach (var conn in new[] { "c1", "c5", "c6", "c7" })
                Check(room.ProcessCommand(conn, new Command { type = "SET_READY", requestId = "r" + (++seq), payload = new CommandPayload { ready = true } }).success, "ready");
            Check(room.ProcessCommand("c1", new Command { type = "START_GAME", requestId = "r" + (++seq) }).success, "start game");
            Check(!room.KickLobbyPlayer("P2", out _), "kick is rejected once the game starts");

            var store = new ClientStateStore();
            store.Apply(new ServerMessage { type = "ROOM_ENDED", errorCode = ErrorCodes.Kicked });
            store.Apply(new ServerMessage { type = "DISCONNECTED", errorCode = "HOST_DISCONNECTED" });
            Check(store.EndReason == ErrorCodes.Kicked, "subsequent socket disconnect does not overwrite KICKED reason");
        }
    }
}
