using System;
using System.Collections.Generic;
using System.Linq;
using BlackWhale.Flow;
using BlackWhale.Rules;
using BlackWhale.Rules.Information;
using BlackWhale.Shared;
using BlackWhale.UI.State;

namespace BlackWhale.Tests
{
    /// <summary>[실험] 그래프 그리기 턴 검증.</summary>
    public static class DrawValidation
    {
        private static void Check(bool ok, string message) => RoomValidation.Check(ok, "DRAW: " + message);
        private static readonly string[] Players = { "P1", "P2", "P3", "P4" };

        public static string[] Run()
        {
            var names = new List<string>();
            Action<string, Action> run = (name, test) => { test(); names.Add("DRAW/" + name); };
            Check(DrawRules.Turns.SequenceEqual(new[] { 3 }) && DrawRules.IsDrawTurn(3) && !DrawRules.IsDrawTurn(5), "draw turn is turn three, never the swap turn");
            run("rules-shape-scale-and-bot-drawings", Rules);
            run("turn-three-draws-votes-hides-one-company-and-reveals-the-author", DrawTurn);
            run("everyone-draws-and-votes-then-the-turn-moves-on-immediately", AllSubmitted);
            run("developer-previous-restores-the-original-market", DeveloperRestore);
            run("four-bots-draw-and-finish-the-game", BotGame);
            DrawRules.UsePreview(true);
            try { run("recording-preview-starts-at-turn-three-drawing", Preview); }
            finally { DrawRules.UsePreview(false); }
            Check(DrawRules.StartTurn == 1, "preview turns back off");
            return names.ToArray();
        }

        private static int[] Ramp(int top)
            => Enumerable.Range(0, DrawRules.Days + 1).Select(d => d <= 25 ? top * d / 25 : top - (d - 25) * top / 3).Select(v => Math.Max(-DrawRules.Scale, Math.Min(DrawRules.Scale, v))).ToArray();

        private static void Rules()
        {
            Check(DrawRules.IsValid(Ramp(800)) && !DrawRules.IsValid(new int[31].Select((v, i) => i == 0 ? 5 : 0).ToArray())
                && !DrawRules.IsValid(new int[30]) && !DrawRules.IsValid(new int[31].Select((v, i) => i == 3 ? 1001 : 0).ToArray()) && !DrawRules.IsValid(null), "drawing validation");
            // Unity JsonUtility는 null을 ""·빈 배열로 보낸다: 클라이언트 복사본은 null로 되돌려야 봇이 투표하고 '투표 안 함'이 맞게 보인다.
            var jsonView = BlackWhale.UI.State.DtoCopy.Copy(new PlayerView { drawVote = "", drawing = new int[0] });
            var jsonDraw = DrawRules.Copy(new DrawTurnState { winnerLabel = "", authorId = "", authorDrawing = new int[0] });
            Check(jsonView.drawVote == null && jsonView.drawing == null && jsonDraw.winnerLabel == null && jsonDraw.authorId == null && jsonDraw.authorDrawing == null, "JsonUtility empty values become null");
            foreach (var company in InvestmentRules.CompanyIds.Where(c => c != "BANK"))
            {
                var path = DrawRules.ToPath(Ramp(800), company, 11);
                int range = DrawRules.RangeBps(company);
                Check(path.Length == 31 && path[0] == 0, "path has 31 closes starting at zero");
                Check(Math.Abs(path[25] - range * 8 / 10) <= range / 10 && path[30] < path[25], company + " keeps the drawn shape at its own scale");
                var known = new int?[31]; foreach (int d in new[] { 4, 11, 19, 23 }) known[d] = path[d];
                Check(DrawRules.Matches(Ramp(800), known, company) && !DrawRules.Matches(Ramp(-800), known, company), "matching against known days");
                var filled = DrawRules.WithDrawing(known, company, null, new[] { new DrawingCard { label = "A", points = DrawRules.VisiblePart(Ramp(800)) } });
                Check(Enumerable.Range(1, 25).All(d => filled[d].HasValue) && !filled[28].HasValue, "a public card fills only days one to twenty-five");
                var own = DrawRules.WithDrawing(known, company, Ramp(800), new DrawingCard[0]);
                Check(own[30].HasValue && own[30] < own[25], "the author's own drawing also knows the hidden ending");
            }
            for (int seed = 0; seed < 300; seed++)
            {
                var auto = DrawRules.AutoDrawing(seed);
                Check(DrawRules.IsValid(auto) && auto.Max() - auto.Min() >= 150, "automatic drawings are valid and not flat");
            }
            var state = new PublicState { draw = new DrawTurnState { active = true, cards = new[] { new DrawingCard { label = "A", points = new[] { 0, 1 } } }, submittedIds = new[] { "P1" } } };
            var copy = DtoCopy.Copy(state); copy.draw.cards[0].points[1] = 9;
            Check(state.draw.cards[0].points[1] == 1 && copy.draw.active && copy.draw.submittedIds[0] == "P1", "public state copy keeps draw fields");
            Check(DtoCopy.Copy(new PlayerView { drawing = new[] { 0, 2 } }).drawing[1] == 2, "player view copy keeps my drawing");
        }

        private sealed class Game
        {
            public TestClock Clock = new TestClock();
            public MarketService Market;
            public GameRoom Room;
            private int seq;
            public Game(int seed, TimerMode mode = TimerMode.Realtime)
            {
                Market = MarketService.CreateStockSystem(seed);
                Room = new GameRoom("DRAW" + seed, Market, new SharedInformationService(Market), Clock, mode, fixedOrderForFixture: true,
                    settings: new GameSettings(5, 6, 2, enableProgressionFeatures: false));
                for (int i = 1; i <= 4; i++) Room.Join("c" + i, "Player " + i);
                for (int i = 1; i <= 4; i++) Send(i, "SET_READY", new CommandPayload { ready = true });
                Check(Send(1, "START_GAME", null).success, "start");
            }
            public CommandResult Send(int p, string type, CommandPayload payload, string id = null)
                => Room.ProcessCommand("c" + p, new Command { type = type, turn = Room.Snapshot().turn, requestId = id ?? "d" + (++seq),
                    developerRevision = Room.Snapshot().developerRevision, payload = payload });
            public void Deadline() { var s = Room.Snapshot(); Clock.Seconds = s.phaseEndsAtServerSeconds; Room.Tick(); }
            public PlayerView LastView(string player) => Views()[player];
            /// <summary>쌓인 메시지를 한 번 비우고 플레이어별 마지막 화면 정보.</summary>
            public Dictionary<string, PlayerView> Views()
            {
                foreach (var d in Room.DrainMessages().Where(d => d.Message.type == "PLAYER_VIEW")) last[d.PlayerId] = d.Message.playerView;
                return last;
            }
            private readonly Dictionary<string, PlayerView> last = new Dictionary<string, PlayerView>();
        }

        private static void DrawTurn()
        {
            const int seed = 9157;
            var g = new Game(seed);
            while (!(g.Room.Snapshot().turn == 3 && g.Room.Snapshot().phase == DrawRules.Phase))
            {
                var s = g.Room.Snapshot();
                Check(s.phase != DrawRules.Phase && (!s.draw.active || (s.turn == 3 && s.phase == StockRules.AugmentPhase)), "no drawing before turn three (turn three opens drawing right after its augment pick)");
                if (s.turn == 2 && s.phase == Protocol.Info)
                    Check(g.Send(1, DrawRules.Submit, new CommandPayload { drawing = Ramp(500) }).errorCode == "WRONG_PHASE", "cannot draw outside the drawing phase");
                g.Deadline();
            }
            var state = g.Room.Snapshot();
            Check(state.draw.active && state.draw.cards.Length == 0 && state.draw.submittedIds.Length == 0 && state.draw.authorId == null, "drawing phase opens empty");
            Check(Math.Abs(state.phaseEndsAtServerSeconds - state.serverElapsedSeconds - DrawRules.Seconds) < 0.01, "drawing phase has its own timer");
            var view = g.LastView("P1");
            Check(view.companies.All(c => (c.visibleWindows?.Length ?? 0) == 0), "no chart values leak before the drawn market is applied");

            Check(g.Send(1, DrawRules.Submit, new CommandPayload { drawing = new int[31].Select((v, i) => i == 0 ? 0 : 5000).ToArray() }).errorCode == "INVALID_DRAWING", "out-of-range drawing rejected");
            Check(g.Send(1, DrawRules.Submit, new CommandPayload { drawing = Ramp(300) }).success, "P1 draws");
            Check(g.Send(1, DrawRules.Submit, new CommandPayload { drawing = Ramp(900) }, "same").success, "P1 can redraw before the deadline");
            Check(g.Send(1, DrawRules.Submit, new CommandPayload { drawing = Ramp(100) }, "same").errorCode == "REQUEST_ID_CONFLICT", "a replayed request id with another drawing is a conflict");
            Check(g.Send(2, DrawRules.Submit, new CommandPayload { drawing = Ramp(-700) }).success, "P2 draws");
            state = g.Room.Snapshot();
            Check(state.phase == DrawRules.Phase && state.draw.submittedIds.SequenceEqual(new[] { "P1", "P2" }), "who has drawn is public, the drawings are not");
            Check(g.LastView("P1").drawing.SequenceEqual(Ramp(900)), "I get my own latest drawing back");

            var before = PatternMarketGenerator.Generate(seed, 3);
            g.Deadline(); // P3·P4는 자동 그림
            state = g.Room.Snapshot();
            Check(state.phase == DrawRules.VotePhase && state.turn == 3, "voting starts after the drawing deadline");
            Check(state.draw.cards.Length == 4 && state.draw.cards.Select(c => c.label).SequenceEqual(DrawRules.Labels)
                && state.draw.cards.All(c => c.points.Length == DrawRules.VisibleDays + 1), "four anonymous cards, days zero to twenty-five only");
            Check(state.draw.cards.Any(c => c.points.SequenceEqual(DrawRules.VisiblePart(Ramp(900)))) && state.draw.cards.Any(c => c.points.SequenceEqual(DrawRules.VisiblePart(Ramp(-700)))), "the hand drawings are on the cards");
            Check(g.LastView("P1").companies.All(c => (c.visibleWindows?.Length ?? 0) == 0), "still no chart values while voting");
            var p3 = g.LastView("P3");
            Check(DrawRules.IsValid(p3.drawing), "a player who did not draw gets an automatic drawing");
            Check(InvestmentRules.CompanyIds.All(id => g.Market.GetWindow(3, id, 1, 30).SequenceEqual(before.companies.Single(c => c.companyId == id).dailyChangesBps.Skip(1))), "no company changes before the vote ends");

            string Label(int[] full) => state.draw.cards.Single(c => c.points.SequenceEqual(DrawRules.VisiblePart(full))).label;
            string p1Card = Label(Ramp(900)), p2Card = Label(Ramp(-700));
            Check(g.Send(1, DrawRules.Vote, new CommandPayload { drawLabel = p1Card }).errorCode == "OWN_DRAWING", "cannot vote for my own drawing");
            Check(g.Send(1, DrawRules.Vote, new CommandPayload { drawLabel = "Z" }).errorCode == "INVALID_DRAWING", "unknown card rejected");
            Check(g.Send(1, DrawRules.Vote, new CommandPayload { drawLabel = p2Card }).success, "P1 votes for P2's drawing");
            Check(g.Send(3, DrawRules.Vote, new CommandPayload { drawLabel = p2Card }).success, "P3 votes for P2's drawing");
            Check(g.Send(4, DrawRules.Vote, new CommandPayload { drawLabel = p1Card }).success && g.Send(4, DrawRules.Vote, new CommandPayload { drawLabel = p2Card }).success, "P4 changes vote before the deadline");
            state = g.Room.Snapshot();
            Check(state.phase == DrawRules.VotePhase && state.draw.voteCounts[Array.IndexOf(DrawRules.Labels, p2Card)] == 3 && state.draw.voteCounts.Sum() == 3, "live vote counts, P2 still to vote");
            Check(state.draw.votes.Length == 0 && state.draw.votedIds.SequenceEqual(new[] { "P1", "P3", "P4" }), "who voted for what stays secret");
            int coinsBefore = g.LastView("P1").coins, coins2Before = g.LastView("P2").coins;
            g.Deadline(); // P2는 투표 안 함
            state = g.Room.Snapshot();
            Check(state.phase == Protocol.Info && state.draw.winnerLabel == p2Card && state.draw.winnerVotes == 3 && state.draw.amplifyPercent == 200, "landslide winner doubles the swing");
            Check(state.draw.authorId == null && state.draw.companyId == null && !state.draw.revealed && state.draw.noHints, "the company and author stay secret");
            var p1View = g.LastView("P1");
            Check(p1View.coins == coinsBefore + DrawRules.VoteBonusCoins && g.LastView("P2").coins == coins2Before, "winning voters get bonus coins, others do not");
            Check(p1View.companies.Where(c => c.companyId != "BANK").All(c => (c.visibleWindows?.Length ?? 0) == 0)
                && (p1View.companies.Single(c => c.companyId == "BANK").visibleWindows?.Length ?? 0) > 0, "no public hint days this turn except the bank");
            var changed = InvestmentRules.CompanyIds.Where(id => !g.Market.GetWindow(3, id, 11, 20).SequenceEqual(before.companies.Single(c => c.companyId == id).dailyChangesBps.Skip(11).Take(20))).ToArray();
            Check(changed.Length == 1 && DrawRules.CanHost(changed[0]), "exactly one non-bank company follows the drawing after the blend days");
            var mixed = InvestmentRules.CompanyIds.Where(id => id != "BANK" && id != changed[0]).ToArray();
            Check(mixed.All(id => !g.Market.GetWindow(3, id, 1, 3).SequenceEqual(before.companies.Single(c => c.companyId == id).dailyChangesBps.Skip(1).Take(3))), "other companies look like the drawing at first");
            Check(g.Market.GetWindow(3, "BANK", 1, 30).SequenceEqual(before.companies.Single(c => c.companyId == "BANK").dailyChangesBps.Skip(1)), "the bank never changes");
            Check(g.Send(1, "BUY_INFORMATION_WINDOW", new CommandPayload { companyId = changed[0], informationDays = 2 }).success, "buying information still works");
            var bought = g.LastView("P1").companies.Single(c => c.companyId == changed[0]).visibleWindows.Where(w => w.source == "PURCHASED").ToArray();
            Check(bought.Length == 2 && bought.All(w => w.dailyChangesBps[0] == g.Market.GetWindow(3, changed[0], w.startDay, 1)[0]), "bought days show the drawn prices");

            while (g.Room.Snapshot().phase != Protocol.Reveal) g.Deadline();
            state = g.Room.Snapshot();
            Check(state.draw.revealed && state.draw.companyId == changed[0] && state.draw.authorId == "P2" && state.draw.authorLabel == p2Card, "market reveal names the company and the author");
            Check(state.draw.votes.Length == 3 && state.draw.votes.All(v => v.label == p2Card), "market reveal shows who voted for what");
            var drawn = g.Market.GetWindow(3, changed[0], 0, 31);
            Check(DrawRules.Matches(state.draw.authorDrawing, drawn.Select(v => (int?)v).ToArray(), changed[0], 200), "the revealed drawing matches the real prices at double swing");

            while (g.Room.Snapshot().turn == 3) g.Deadline();
            state = g.Room.Snapshot();
            Check(state.turn == 4 && !state.draw.active && state.draw.cards.Length == 0, "drawing ends after its turn");
            Check(g.LastView("P1").companies.Any(c => c.companyId != "BANK" && c.visibleWindows?.Any(w => w.source == "PUBLIC") == true), "public hint days come back on turn four");
            Check(g.Market.GetWindow(3, changed[0], 1, 30).SequenceEqual(drawn.Skip(1)), "turn three keeps its drawn market in history");
            while (g.Room.Snapshot().phase != Protocol.Ended) g.Deadline();
            Check(g.Market.GetScoreboard(6)?.gameComplete == true, "game still finishes at turn six");
        }

        private static void AllSubmitted()
        {
            var g = new Game(4242);
            while (g.Room.Snapshot().phase != DrawRules.Phase) g.Deadline();
            for (int i = 1; i <= 3; i++) g.Send(i, DrawRules.Submit, new CommandPayload { drawing = Ramp(200 * i) });
            Check(g.Room.Snapshot().phase == DrawRules.Phase, "waits for the last player");
            Check(g.Send(4, DrawRules.Submit, new CommandPayload { drawing = Ramp(-400) }).success, "last drawing");
            var s = g.Room.Snapshot();
            Check(s.phase == DrawRules.VotePhase && s.draw.cards.Length == 4, "voting starts immediately once everyone has drawn");
            Check(g.Send(4, DrawRules.Submit, new CommandPayload { drawing = Ramp(-200) }).errorCode == "WRONG_PHASE", "no redraw after the deadline");
            // 1표씩 나눠 찍으면 동점 → 추첨, 배율 1배
            var own = Enumerable.Range(1, 4).ToDictionary(i => i, i => s.draw.cards.Single(c => c.points.SequenceEqual(DrawRules.VisiblePart(i == 4 ? Ramp(-400) : Ramp(200 * i)))).label);
            for (int i = 1; i <= 4; i++) Check(g.Send(i, DrawRules.Vote, new CommandPayload { drawLabel = own[i % 4 + 1] }).success, "split vote");
            s = g.Room.Snapshot();
            Check(s.phase == Protocol.Info && s.draw.winnerVotes == 1 && s.draw.amplifyPercent == 100 && own.Values.Contains(s.draw.winnerLabel), "information starts once everyone voted; a tie is drawn by lot at normal swing");
        }

        private static void DeveloperRestore()
        {
            const int seed = 3131;
            var g = new Game(seed, TimerMode.Developer);
            while (g.Room.Snapshot().phase != DrawRules.Phase) Check(g.Send(1, "DEV_NEXT", null).success, "developer next");
            var original = InvestmentRules.CompanyIds.ToDictionary(id => id, id => g.Market.GetWindow(3, id, 1, 30));
            Check(g.Send(1, "DEV_NEXT", null).success && g.Room.Snapshot().phase == DrawRules.VotePhase, "developer next finishes drawing");
            Check(g.Send(1, "DEV_NEXT", null).success && g.Room.Snapshot().phase == Protocol.Info, "developer next finishes voting");
            Check(InvestmentRules.CompanyIds.Count(id => !g.Market.GetWindow(3, id, 1, 30).SequenceEqual(original[id])) >= 1, "the market changed");
            Check(g.Send(1, "DEV_PREVIOUS", null).success && g.Room.Snapshot().phase == DrawRules.VotePhase, "developer previous goes back to voting");
            Check(InvestmentRules.CompanyIds.All(id => g.Market.GetWindow(3, id, 1, 30).SequenceEqual(original[id])) && g.Room.Snapshot().draw.winnerLabel == null, "the original market is restored");
            Check(g.Send(1, "DEV_PREVIOUS", null).success && g.Room.Snapshot().phase == DrawRules.Phase && g.Room.Snapshot().draw.cards.Length == 0, "and back to drawing");
            Check(g.Send(2, DrawRules.Submit, new CommandPayload { drawing = Ramp(600) }).success, "drawing again after going back");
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

        private static void BotGame()
        {
            var r = PlayBots(5150);
            Check(r.Finished, "bots finish all six turns");
            Check(r.AllDrew, "all four bots hand in a drawing before the deadline");
            Check(r.AllVoted, "all four bots vote before the deadline");
            Check(r.SawCards && r.Trades > 0, "bots see the cards and trade");
        }

        private sealed class BotRun { public bool Finished, AllDrew, AllVoted, SawCards; public int Trades, AuthorReturn, OthersReturn, AllReturn; public string Company; }

        /// <summary>봇 4명 한 판. 3턴(그리기 턴) 그린 사람과 나머지의 수익률을 함께 돌려준다.</summary>
        private static BotRun PlayBots(int seed)
        {
            var clock = new TestClock();
            var market = MarketService.CreateStockSystem(seed);
            var room = new GameRoom("DRAWBOT", market, new SharedInformationService(market), clock, fixedOrderForFixture: true,
                settings: new GameSettings(5, 6, 2, enableProgressionFeatures: false));
            var clients = Enumerable.Range(1, 4).Select(i => new LoopClient { Room = room, Connection = "b" + i }).ToArray();
            var bots = clients.Select((c, i) => new BlackWhale.UI.Dev.DevBot(c, 0, i + 3)).ToArray();
            for (int i = 0; i < 4; i++) room.Join(clients[i].Connection, "Bot " + (i + 1));
            bool allDrew = false, allVoted = false, sawCards = false; int trades = 0; string author = null, company = null;
            for (int step = 0; step < 20000 && room.Snapshot().phase != Protocol.Ended; step++)
            {
                clock.Seconds += 0.25; room.Tick();
                foreach (var d in room.DrainMessages())
                {
                    clients[int.Parse(d.PlayerId.Substring(1)) - 1].Receive(d.Message);
                    if (d.Message.type == "COMMAND_RESULT" && d.Message.response.type == StockRules.Position + "_RESULT" && d.Message.response.success) trades++;
                }
                for (int i = 0; i < 4; i++) bots[i].Update((float)clock.Seconds);
                var s = room.Snapshot();
                if (s.phase == DrawRules.Phase && s.draw.submittedIds.Length == 4) allDrew = true;
                if (s.turn == 3 && s.phase == Protocol.Info && s.draw.cards.Length == 4 && s.draw.winnerLabel != null) sawCards = true;
                if (s.turn == 3 && s.phase == DrawRules.VotePhase && !allDrew) allDrew = market.DrawingSubmitters.Length == 4;
                if (s.turn == 3 && s.phase == Protocol.Info && !allVoted) allVoted = market.Voters.Length == 4;
                if (s.turn == 3 && s.draw.revealed) { author = s.draw.authorId; company = s.draw.companyId; }
            }
            foreach (var b in bots) b.Dispose();
            var run = new BotRun { Finished = room.Snapshot().phase == Protocol.Ended && market.GetScoreboard(6)?.gameComplete == true,
                AllDrew = allDrew, AllVoted = allVoted, SawCards = sawCards, Trades = trades, Company = author == null ? null : company };
            var board = market.GetScoreboard(3);
            if (board != null) run.AllReturn = (int)board.rows.Average(x => x.turnReturnBps);
            if (author != null && board != null)
            {
                run.AuthorReturn = board.rows.Single(x => x.playerId == author).turnReturnBps;
                run.OthersReturn = (int)board.rows.Where(x => x.playerId != author).Average(x => x.turnReturnBps);
            }
            return run;
        }

        /// <summary>--draw-sim N: 봇 N판으로 그리기 턴 균형 보기(그린 사람 vs 나머지 3턴 수익률).</summary>
        public static string[] Simulate(int games)
        {
            var runs = Enumerable.Range(0, games).Select(i => PlayBots(1000 + i * 37)).Where(r => r.Finished).ToArray();
            var lines = new List<string> { "games " + runs.Length,
                "turn-3 author avg return " + (runs.Average(r => r.AuthorReturn) / 100.0).ToString("0.0") + "% vs others " + (runs.Average(r => r.OthersReturn) / 100.0).ToString("0.0") + "%",
                "author beats others in " + runs.Count(r => r.AuthorReturn > r.OthersReturn) + "/" + runs.Length };
            lines.AddRange(runs.GroupBy(r => r.Company).OrderBy(g => g.Key).Select(g => g.Key + " drawn " + g.Count() + "x"));
            // 비교: 그리기 턴을 끈 같은 판들의 3턴 평균 수익률
            var saved = DrawRules.Turns; DrawRules.Turns = new int[0];
            try
            {
                var plain = Enumerable.Range(0, games).Select(i => PlayBots(1000 + i * 37)).Where(r => r.Finished).Select(r => r.AllReturn).ToArray();
                lines.Add("same games without drawing: turn-3 avg return " + (plain.Average() / 100.0).ToString("0.0") + "%");
            }
            finally { DrawRules.Turns = saved; }
            return lines.ToArray();
        }

        private static void Preview()
        {
            var g = new Game(7741);
            var s = g.Room.Snapshot();
            Check(s.turn == 3 && s.phase == DrawRules.Phase && s.draw.active, "recording preview starts directly at the turn-three drawing");
            Check(Players.All(id => g.Market.GetPortfolio(id).augments.Length == 1), "the turn-one augment was auto-picked");
            Check(g.Market.GetScoreboard(2) != null && g.Market.GetScoreboard(3) == null, "turns one and two settled, three open");
            Check(g.Send(1, DrawRules.Submit, new CommandPayload { drawing = Ramp(700) }).success, "drawing works after skipping");
            while (g.Room.Snapshot().phase != Protocol.Ended) g.Deadline();
            Check(g.Market.GetScoreboard(6)?.gameComplete == true, "game still finishes at turn six");
        }
    }
}
