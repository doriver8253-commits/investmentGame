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
    /// <summary>[실험] 증강 "풀베팅 (위험)" 검증: 2배 손익, -30% 강제 청산, 게임당 1회, 익명 알림, 교환 턴 금지, 봇 사용.</summary>
    public static class LeverageValidation
    {
        private static void Check(bool ok, string message) => RoomValidation.Check(ok, "LEVERAGE: " + message);
        private static readonly string[] Players = { "P1", "P2", "P3", "P4" };

        public static string[] Run()
        {
            var names = new List<string>();
            Action<string, Action> run = (name, test) => { test(); names.Add("LEVERAGE/" + name); };
            LeverageRules.UsePreview(false);
            run("augment-is-ninth-candidate-and-long-term-unchanged", Catalog);
            run("doubles-gains-and-losses-from-the-next-day", Doubles);
            run("forced-liquidation-at-minus-thirty-percent", Liquidation);
            run("once-per-game-not-bank-needs-augment", OncePerGame);
            LeverageRules.UsePreview(true);
            try
            {
                run("room-command-anonymous-count", RoomCommand);
                SwapRules.UsePreview(true);
                try { run("blocked-in-swap-turn", SwapBlocked); }
                finally { SwapRules.UsePreview(false); }
                run("bots-pick-and-use-it", Bots);
            }
            finally { LeverageRules.UsePreview(false); }
            return names.ToArray();
        }

        private static List<string> OwnedAugments(MarketService market, string id)
        {
            var dictionary = (IDictionary)typeof(MarketService).GetField("stockPlayers", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(market);
            var player = dictionary[id]; return (List<string>)player.GetType().GetField("Augments").GetValue(player);
        }
        /// <summary>AI만 30일 동안 곧게 오르거나(+) 내리는(-) 시장(그리기 턴과 같은 방식으로 이번 턴 AI 주가를 바꿔 끼운다).</summary>
        private static MarketService Line(int seed, int amplitudeBps, bool down)
        {
            var m = MarketService.CreateStockSystem(seed);
            m.BeginTurn(new RequestContext("L", 1, Protocol.Info), Players);
            var path = Enumerable.Range(0, 31).Select(d => (down ? -1 : 1) * amplitudeBps * d / 30).ToArray();
            typeof(MarketService).GetMethod("ApplyDrawnMarket", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(m, new object[] { "AI", path, new int[31] });
            Check(m.GetWindow(1, "AI", 30, 1)[0] == path[30], "test market line");
            m.BeginLiveTrading();
            return m;
        }
        private static RequestContext Live(string player, int turn = 1) => new RequestContext("L", turn, Protocol.Investment, player);
        private static int AiReturn(MarketService m, string player, int turn = 1)
            => m.GetSettlementDetail(turn).Single(p => p.playerId == player).companyProfits.Single(c => c.companyId == "AI").returnBps;
        private static long AiProfit(MarketService m, string player, int turn = 1)
            => m.GetSettlementDetail(turn).Single(p => p.playerId == player).companyProfits.Single(c => c.companyId == "AI").profit;

        private static void Catalog()
        {
            Check(StockRules.Augments.Contains(LeverageRules.Id) && StockRules.Augments.Contains("LONG_TERM") && StockRules.Augments.Length == 8, "leverage is added next to long-term, eight augments");
            Check(StockRules.Name(LeverageRules.Id) == "풀베팅 (위험)" && StockRules.Description(LeverageRules.Id).Contains("4배"), "name and description");
            // 장기 투자의 힘(2배) + 풀베팅(4배 = 원래 + 3배 추가)
            var m = Line(41, 3000, false);
            OwnedAugments(m, "P1").Add("LONG_TERM"); OwnedAugments(m, "P1").Add(LeverageRules.Id); OwnedAugments(m, "P2").Add("LONG_TERM");
            foreach (var p in new[] { "P1", "P2", "P3" }) Check(m.SetPosition(Live(p), new ShareOrder { companyId = "AI", targetShares = 5 }).Success, "buy");
            Check(m.UseLeverage(Live("P1"), "AI").Success, "lever");
            m.LockPortfolios(); m.SettleTurn(new RequestContext("L", 1, Protocol.Reveal));
            int plain = AiReturn(m, "P3"), longTerm = AiReturn(m, "P2"), both = AiReturn(m, "P1");
            Check(plain > 0 && Math.Abs(longTerm - plain * 2) <= 3, "long-term doubles the plain gain");
            Check(Math.Abs(both - (longTerm + plain * 3)) <= 3, "leverage adds three more plain gains on top of long-term (x2 + x3)");
        }

        private static void Doubles()
        {
            foreach (bool down in new[] { false, true })
            {
                var m = Line(42, 900, down); // 9% * 4 = 36% (no liquidation at -40%)
                OwnedAugments(m, "P1").Add(LeverageRules.Id);
                foreach (var p in new[] { "P1", "P2" }) Check(m.SetPosition(Live(p), new ShareOrder { companyId = "AI", targetShares = 10 }).Success, "buy");
                Check(m.UseLeverage(Live("P1"), "AI").Success, "lever before day one");
                var portfolio = m.GetPortfolio("P1");
                Check(portfolio.leverageTurn == 1 && portfolio.leverageUses == 1 && portfolio.leverageCompany == "AI" && !portfolio.leverageLiquidated, "portfolio shows the leverage");
                Check(m.GetPortfolio("P2").leverageTurn == 0 && m.GetPortfolio("P2").leverageCompany == null, "others' portfolios do not");
                m.LockPortfolios(); m.SettleTurn(new RequestContext("L", 1, Protocol.Reveal));
                int lever = AiReturn(m, "P1"), plain = AiReturn(m, "P2");
                Check(plain != 0 && Math.Abs(lever - plain * 4) <= 4, (down ? "losses" : "gains") + " are quadrupled (" + lever + " vs " + plain + ")");
                Check(Math.Abs(AiProfit(m, "P1") - AiProfit(m, "P2") * 4) <= 4, "settled money is quadrupled too");
                Check(m.GetRevealedMarket(new RequestContext("L", 1, Protocol.Reveal)).Single(c => c.companyId == "AI").investments.Single(p => p.playerId == "P1").returnBps == lever,
                    "revealed summary matches settlement");
            }
            // 10일차에 걸면 11일차부터만 4배
            var mid = Line(43, 3000, false);
            OwnedAugments(mid, "P1").Add(LeverageRules.Id);
            foreach (var p in new[] { "P1", "P2" }) mid.SetPosition(Live(p), new ShareOrder { companyId = "AI", targetShares = 10 });
            for (int d = 0; d < 10; d++) mid.SimulateDay();
            // 0일차(1일차 공개 전)에 진입했으므로 레버리지 전 보유 손익은 1~10일차 전체이다.
            int before = mid.GetWindow(1, "AI", 10, 1)[0];
            Check(mid.UseLeverage(Live("P1"), "AI").Success && mid.GetPortfolio("P1").leverageStartDay == 10, "lever on day ten");
            mid.LockPortfolios(); mid.SettleTurn(new RequestContext("L", 1, Protocol.Reveal));
            int full = AiReturn(mid, "P2");
            Check(Math.Abs(AiReturn(mid, "P1") - (full + 3 * (full - before))) <= 4, "only days after the leverage are quadrupled");
        }

        private static void Liquidation()
        {
            var m = Line(44, 9000, true); // AI -90% over 30 days = -3%/day, leveraged -12%/day -> liquidates on day 5 at -60%
            OwnedAugments(m, "P1").Add(LeverageRules.Id);
            foreach (var p in new[] { "P1", "P2" }) m.SetPosition(Live(p), new ShareOrder { companyId = "AI", targetShares = 10 });
            m.UseLeverage(Live("P1"), "AI");
            int liquidatedOn = 0;
            for (int d = 1; d <= 30; d++)
            {
                m.SimulateDay();
                if (liquidatedOn == 0 && m.GetPortfolio("P1").leverageLiquidated) liquidatedOn = d;
            }
            var p1 = m.GetPortfolio("P1");
            Check(liquidatedOn == 5, "liquidated on day 5 at -60% (day " + liquidatedOn + ")");
            Check(p1.leverageReturnBps <= LeverageRules.LiquidationBps && p1.leverageReturnBps > LeverageRules.LiquidationBps - 1300, "liquidation happens right at the -60% line (" + p1.leverageReturnBps + ")");
            Check(p1.holdings.Single(h => h.companyId == "AI").shares == 0 && p1.holdings.Single(h => h.companyId == "AI").activeShares == 0, "all AI shares are sold");
            Check(m.GetShareMarket().Single(c => c.companyId == "AI").fills.Any(f => f.playerId == "P1" && f.quantity == -10 && f.day == liquidatedOn), "the forced sale is a public fill");
            Check(m.LiquidatedThisTurn == 1 && m.LeveragedThisTurn == 1, "anonymous counts");
            Check(m.LeveragedCompaniesThisTurn.SequenceEqual(new[] { "AI" }) && m.LiquidatedCompaniesThisTurn.SequenceEqual(new[] { "AI" }), "leveraged and liquidated company names are exposed publicly");
            m.LockPortfolios(); m.SettleTurn(new RequestContext("L", 1, Protocol.Reveal));
            int lever = AiReturn(m, "P1"), plain = AiReturn(m, "P2");
            // 10주 배분금(33.3% = 33,333,333원)의 -60% = 약 -20,000,000원 손실(총자산의 -20.0%)
            Check(lever > plain && lever <= -5900 && lever > -7200, "liquidation caps the loss near -60% of allocated shares (" + lever + " vs holding " + plain + ")");
            long expectedLoss = StockRules.InitialAssets * 10L / 30L * (-6000) / 10000L;
            Check(Math.Abs(AiProfit(m, "P1") - expectedLoss) <= 10, "allocated 10/30 share capital loses 60% (~20.0% of total assets)");
            Check(m.SetPosition(Live("P1"), new ShareOrder { companyId = "AI", targetShares = 1 }).ErrorCode == "ORDER_LOCKED", "turn locked");
        }

        private static void OncePerGame()
        {
            var m = Line(45, 2000, false);
            OwnedAugments(m, "P1").Add(LeverageRules.Id);
            Check(m.UseLeverage(Live("P2"), "AI").ErrorCode == "LEVERAGE_UNAVAILABLE", "needs the augment");
            Check(m.UseLeverage(Live("P1"), "NOPE").ErrorCode == "INVALID_COMPANY", "unknown company");
            Check(m.UseLeverage(Live("P1"), "BIO").Success, "first use");
            Check(m.UseLeverage(Live("P1"), "AI").ErrorCode == "LEVERAGE_USED", "second use in the same turn is blocked");
            m.LockPortfolios(); m.SettleTurn(new RequestContext("L", 1, Protocol.Reveal));
            m.BeginTurn(new RequestContext("L", 2, Protocol.Info), Players); m.BeginLiveTrading();
            Check(m.UseLeverage(Live("P1", 2), "AI").ErrorCode == "LEVERAGE_UNAVAILABLE", "leverage augment is gone in the next turn (it can never be picked again)");
            var p2 = m.GetPortfolio("P1");
            var s2 = new PublicState { turn = 2, stockSystem = true, phase = Protocol.Investment };
            Check(!p2.augments.Contains(LeverageRules.Id) && p2.leverageCompany == null && m.LeveragedThisTurn == 0, "turn 2: the augment expired with its turn");
            Check(!LeverageRules.CanUse(s2, p2, "AI"), "client hides the button once the augment is gone");
            var fresh = new PortfolioState { augments = new[] { LeverageRules.Id } };
            Check(LeverageRules.CanUse(s2, fresh, "AI") && LeverageRules.CanUse(s2, fresh, "BANK"), "client shows leverage for all companies including BANK before use");
            s2.swapTurn = true; Check(!LeverageRules.CanUse(s2, fresh, "AI"), "client hides it in the swap turn");
        }

        private sealed class Game
        {
            public TestClock Clock = new TestClock();
            public MarketService Market;
            public GameRoom Room;
            private int seq;
            public Game(int seed)
            {
                Market = MarketService.CreateStockSystem(seed);
                Room = new GameRoom("LEV" + seed, Market, new SharedInformationService(Market), Clock, fixedOrderForFixture: true,
                    settings: new GameSettings(5, 6, 2, enableProgressionFeatures: false));
                for (int i = 1; i <= 4; i++) Room.Join("c" + i, "Player " + i);
                for (int i = 1; i <= 4; i++) Send(i, "SET_READY", new CommandPayload { ready = true });
                Check(Send(1, "START_GAME", null).success, "start");
            }
            public CommandResult Send(int p, string type, CommandPayload payload)
                => Room.ProcessCommand("c" + p, new Command { type = type, turn = Room.Snapshot().turn, requestId = "l" + (++seq),
                    developerRevision = Room.Snapshot().developerRevision, payload = payload });
            public void Deadline() { var s = Room.Snapshot(); Clock.Seconds = s.phaseEndsAtServerSeconds; Room.Tick(); }
            public void Until(string phase) { for (int g = 0; g < 50 && Room.Snapshot().phase != phase; g++) Deadline(); }
        }

        private static void RoomCommand()
        {
            var g = new Game(7741);
            Check(g.Room.Snapshot().phase == StockRules.AugmentPhase, "turn one augment selection");
            Check(Players.All(id => g.Market.GetPortfolio(id).candidates[0] == LeverageRules.Id), "recording preview puts leverage first");
            Check(g.Send(1, StockRules.Choose, new CommandPayload { augmentId = LeverageRules.Id }).success, "P1 picks leverage");
            Check(g.Send(2, StockRules.Choose, new CommandPayload { augmentId = g.Market.GetPortfolio("P2").candidates[1] }).success, "P2 picks something else");
            g.Until(Protocol.Investment);
            Check(g.Room.Snapshot().phase == Protocol.Investment && g.Room.Snapshot().leverageCount == 0, "trading starts with no leverage");
            Check(g.Send(1, LeverageRules.Use, new CommandPayload { companyId = "AI" }).success, "P1 uses leverage by command");
            var s = g.Room.Snapshot();
            Check(s.leverageCount == 1 && s.liquidationCount == 0, "everyone sees one leverage");
            Check(s.leverageCompanies != null && s.leverageCompanies.SequenceEqual(new[] { "AI" }), "everyone sees the leveraged company name");
            Check(g.Send(2, LeverageRules.Use, new CommandPayload { companyId = "AI" }).errorCode == "LEVERAGE_UNAVAILABLE", "P2 without the augment is refused");
            Check(g.Send(1, LeverageRules.Use, new CommandPayload { companyId = "BIO" }).errorCode == "LEVERAGE_USED", "P1 cannot use it twice");
            var views = g.Room.DrainMessages().Where(d => d.Message.type == "PLAYER_VIEW").GroupBy(d => d.PlayerId).ToDictionary(x => x.Key, x => x.Last().Message.playerView);
            Check(views["P1"].portfolio.leverageCompany == "AI" && views["P2"].portfolio.leverageCompany == null, "only P1's own view names the company");
            var copy = DtoCopy.Copy(s);
            Check(copy.leverageCount == 1 && copy.leverageCompanies != null && copy.leverageCompanies.SequenceEqual(new[] { "AI" }), "client copy keeps the count and company");
            while (g.Room.Snapshot().phase != Protocol.Ended) g.Deadline();
            Check(g.Market.GetScoreboard(6)?.gameComplete == true, "game finishes");
        }

        private static void SwapBlocked()
        {
            var g = new Game(7742);
            var s = g.Room.Snapshot();
            Check(s.turn == 5 && s.swapTurn, "swap preview at turn five");
            g.Until(Protocol.Investment);
            Check(g.Send(1, LeverageRules.Use, new CommandPayload { companyId = "AI" }).errorCode == "LEVERAGE_SWAP", "cannot burn the controlled account's leverage");
            Check(g.Room.Snapshot().leverageCount == 0, "nothing used");
        }

        private sealed class LoopClient : IGameClient
        {
            public GameRoom Room; public string Connection;
            public event Action<ServerMessage> MessageReceived;
            public void SendCommand(Command c) => Room.ProcessCommand(Connection, c);
            public void Pump() { }
            public void Dispose() { }
            public void Receive(ServerMessage m) => MessageReceived?.Invoke(m);
        }
        public sealed class BotRun { public bool Finished; public int Used, Liquidated, LeverReturn, OthersReturn, Turns; }

        /// <summary>봇 4명 한 판(풀베팅 녹화용 설정: 모두 1턴에 풀베팅을 고른다).</summary>
        public static BotRun PlayBots(int seed)
        {
            var clock = new TestClock();
            var market = MarketService.CreateStockSystem(seed);
            var room = new GameRoom("LEVBOT", market, new SharedInformationService(market), clock, fixedOrderForFixture: true,
                settings: new GameSettings(5, 6, 2, enableProgressionFeatures: false));
            var clients = Enumerable.Range(1, 4).Select(i => new LoopClient { Room = room, Connection = "b" + i }).ToArray();
            var bots = clients.Select((c, i) => new BlackWhale.UI.Dev.DevBot(c, 0, i + 3)).ToArray();
            for (int i = 0; i < 4; i++) room.Join(clients[i].Connection, "Bot " + (i + 1));
            var used = new Dictionary<string, int>();
            var liquidated = new Dictionary<int, int>();
            for (int step = 0; step < 20000 && room.Snapshot().phase != Protocol.Ended; step++)
            {
                clock.Seconds += 0.25; room.Tick();
                foreach (var d in room.DrainMessages())
                {
                    clients[int.Parse(d.PlayerId.Substring(1)) - 1].Receive(d.Message);
                    if (d.Message.type == "COMMAND_RESULT" && d.Message.response.type == LeverageRules.Use + "_RESULT" && d.Message.response.success)
                        used[d.PlayerId] = room.Snapshot().turn;
                }
                for (int i = 0; i < 4; i++) bots[i].Update((float)clock.Seconds);
                var s = room.Snapshot();
                if (s.phase == Protocol.Investment) liquidated[s.turn] = Math.Max(liquidated.TryGetValue(s.turn, out var n) ? n : 0, s.liquidationCount);
            }
            foreach (var b in bots) b.Dispose();
            var run = new BotRun { Finished = room.Snapshot().phase == Protocol.Ended && market.GetScoreboard(6)?.gameComplete == true, Used = used.Count };
            foreach (var u in used)
            {
                var board = market.GetScoreboard(u.Value);
                run.LeverReturn += board.rows.Single(x => x.playerId == u.Key).turnReturnBps;
                run.OthersReturn += (int)board.rows.Where(x => x.playerId != u.Key).Average(x => x.turnReturnBps);
                run.Turns++;
            }
            run.Liquidated = liquidated.Values.Sum();
            return run;
        }

        private static void Bots()
        {
            var r = PlayBots(5150);
            Check(r.Finished, "bots finish all six turns");
            Check(r.Used >= 1, "at least one bot uses its leverage (" + r.Used + ")");
        }

        /// <summary>--leverage-sim N: 봇 N판. 레버리지를 쓴 턴의 수익률을 같은 턴 나머지 평균과 비교.</summary>
        public static string[] Simulate(int games)
        {
            LeverageRules.UsePreview(true);
            try
            {
                var runs = Enumerable.Range(0, games).Select(i => PlayBots(2000 + i * 41)).Where(r => r.Finished).ToArray();
                int turns = Math.Max(1, runs.Sum(r => r.Turns));
                return new[] { "games " + runs.Length,
                    "leverage used " + runs.Sum(r => r.Used) + " times (of " + runs.Length * 4 + " bots), forced liquidations " + runs.Sum(r => r.Liquidated),
                    "leverage turn avg return " + (runs.Sum(r => r.LeverReturn) / 100.0 / turns).ToString("0.0") + "% vs others same turn " + (runs.Sum(r => r.OthersReturn) / 100.0 / turns).ToString("0.0") + "%" };
            }
            finally { LeverageRules.UsePreview(false); }
        }
    }
}
