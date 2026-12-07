using System;
using System.Collections.Generic;
using System.Linq;
using BlackWhale.Shared;
using BlackWhale.UI.Presentation;
using BlackWhale.UI.State;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

namespace BlackWhale.UI.View
{
    public sealed class StockSystemPage
    {
        public const float LiveTradeFadeSeconds = 1f;
        private sealed class TradeFlashFade : MonoBehaviour
        {
            private Outline _frame;
            private Text _marker;
            private Color _baseColor;
            private float _startTime;
            private float _duration = LiveTradeFadeSeconds;
            private Action _onFinished;
            private bool _active;

            public void StartFade(Outline frame, Text marker, Color color, string text, float startTime, float duration, Action onFinished)
            {
                _frame = frame;
                _marker = marker;
                _baseColor = color;
                _startTime = startTime;
                _duration = Mathf.Max(0.05f, duration);
                _onFinished = onFinished;
                _active = true;
                if (_marker != null) _marker.text = text;
                Apply(Time.unscaledTime);
            }

            public void StopFade()
            {
                _active = false;
            }

            private void Update()
            {
                if (_active) Apply(Time.unscaledTime);
            }

            private void Apply(float now)
            {
                float elapsed = Mathf.Max(0f, now - _startTime);
                float alpha = 1f - Mathf.Clamp01(elapsed / _duration);
                if (alpha <= 0.001f)
                {
                    _active = false;
                    if (_frame != null) { _frame.enabled = false; _frame.effectDistance = Vector2.zero; }
                    if (_marker != null) _marker.gameObject.SetActive(false);
                    var done = _onFinished; _onFinished = null;
                    done?.Invoke();
                    return;
                }
                var faded = new Color(_baseColor.r, _baseColor.g, _baseColor.b, _baseColor.a * alpha);
                if (_frame != null)
                {
                    _frame.enabled = true;
                    _frame.effectColor = faded;
                    _frame.effectDistance = new Vector2(3, -3);
                }
                if (_marker != null)
                {
                    _marker.gameObject.SetActive(true);
                    _marker.color = faded;
                }
            }
        }
        private sealed class Card
        {
            public RectTransform PanelRect;
            public Text Heading, Owners, Position;
            public int Quantity = 1;
            public int LiveTradeDirection;
            public float LiveTradeAt = -10f;
            public TradeFlashFade TradeFade;
            public Button[] Actions;
            public BarChartGraphic Chart;
            public RectTransform Inventory, SliderRoot;
            public Slider Slider;
            public Image[] Units;
            public Text Count, Stamp, LiveStamp; // 손잡이 위 '내 n주', 매진 도장(경쟁·실시간)
            public Color[] LastColors;           // 직전 칸 색(새로 채워진 칸만 튀어 오르게)
            public bool WasSoldOut;
            public Image[] BankUnits;            // BANK: 내 30칸 중 자동 예금 칸
            public Text BankLabel;
            public Outline Frame;                // 보유 중인 기업 강조 테두리
            public Image TradableDot;            // 보유 중인 기업 왼쪽 위 상태 점
            public RectTransform MineBadge;      // '내 n주 · 매매 가능'
            public Text MineBadgeText;
            public RectTransform PnlBadge;       // 실시간 보유 수익률 배지(+12.5% · +410만)
            public Image PnlBadgeBg;
            public Text PnlBadgeText;
            public int LastLiveReturnBps;
            public int LastFillCount = -1;
            public Text TradeMarker;
            public int InitialShares;
            public Image Shade;                  // 미보유 기업 흐린 덮개
            public Button Leverage;              // [실험] 풀베팅: 레버리지 사용 버튼(두 번 눌러 확정)
            public Text LeverageText;
            public float LeverageArmedUntil;
        }
        // 연출(D): 현재 차례 시간 막대·긴박감·내 차례 알림
        private Image currentBar;
        private UrgencyEdges urgency;
        private RectTransform currentSlot;
        private Text currentSlotText;
        private int lastPulseSecond = -1;
        private bool myTurnNow;
        /// <summary>현재 차례 남은 시간(소수). TabletView의 서버 시계에서 받는다. 표시 연출에만 쓴다.</summary>
        public Func<double> RemainingExact;
        private readonly RectTransform root;
        private readonly GameClientController controller;
        private readonly Dictionary<string, Card> cards = new Dictionary<string, Card>();
        private readonly Dictionary<string, int> targets = new Dictionary<string, int>();
        private string builtKey, draggingCompany, focus = "AI";
        private Text summary;
        private Button finish;
        public Action<string> OpenPlan;
        public StockSystemPage(RectTransform parent, GameClientController controller) { root = parent; this.controller = controller; }
        private PublicState State => controller.Store.Public;
        private PortfolioState Portfolio => controller.Store.View?.portfolio;
        /// <summary>내가 매매하는 계좌. [실험] 교환 턴에는 조종 중인 다음 자리 사람의 계좌.</summary>
        private string Me => SwapRules.ActingAccount(State, controller.LocalPlayerId);
        private string MeName => LiveScreenModels.Name(State, Me);
        private string BuildKey => State.turn + ":" + State.phase + ":" + State.selectionIndex + ":" + State.currentPlayerId + ":" + State.developerRevision;
        private bool Editable => controller.CanDraftShares();
        private int Holding(string id) => State.shareMarket?.FirstOrDefault(c => c.companyId == id)?.owners?.Where(v => v.playerId == Me)
            .Sum(v => v.shares + v.reserved)
            ?? Portfolio?.holdings?.FirstOrDefault(v => v.companyId == id)?.shares ?? 0;
        /// <summary>증강 선택 중 '차트 보기' 버튼: 정보(차트) 창으로 넘어가 차트를 본다(롤토체스처럼 고르다가 잠깐 확인).</summary>
        public Action ShowChart;
        private DrawTurnPanel drawPanel; // [실험] 그리기 턴
        private DrawVotePanel votePanel; // [실험] 그림 투표
        public bool TryRefresh()
        {
            if (State?.phase == DrawRules.Phase)
            {
                // 같은 그리기 단계에서는 다시 만들지 않는다(그리던 그림이 지워지지 않게). 상태 글자만 갱신.
                if (!controller.HasCurrentPlayerView || drawPanel == null || drawPanel.Key != BuildKey || builtKey != BuildKey) return false;
                drawPanel.Refresh(RemainingExact?.Invoke() ?? 0); return true;
            }
            if (State?.phase == DrawRules.VotePhase)
            {
                if (!controller.HasCurrentPlayerView || votePanel == null || votePanel.Key != BuildKey || builtKey != BuildKey) return false;
                votePanel.Refresh(); return true;
            }
            if (!controller.HasCurrentPlayerView || Portfolio == null || State.phase == StockRules.AugmentPhase || builtKey != BuildKey || cards.Count == 0) return false;
            RefreshCards(); return true;
        }
        public void Build()
        {
            cards.Clear(); targets.Clear(); draggingCompany = null; builtKey = BuildKey;
            if (!controller.HasCurrentPlayerView || Portfolio == null) { Label(root, "이번 턴의 주식·증강 정보를 기다리고 있습니다.", 0, 80); return; }
            if (State.phase == StockRules.AugmentPhase) { BuildAugments(); return; }
            if (State.phase == DrawRules.Phase) { drawPanel = new DrawTurnPanel(controller); drawPanel.Build(root, BuildKey); return; }
            if (State.phase == DrawRules.VotePhase) { votePanel = new DrawVotePanel(controller); votePanel.Build(root, BuildKey); return; }
            foreach (string id in UiRules.CompanyIds) targets[id] = Holding(id);
            if (State.phase == Protocol.Selection) BuildOrderStrip();
            summary = Label(root, "", State.phase == Protocol.Investment ? 2 : 49, 29, 13); summary.name = "StockPurchaseSummary";
            var grid = UiKit.Rect(root, "ShareMarketGrid"); UiKit.Stretch(grid, 0, State.phase == Protocol.Investment ? 34 : 82, 0, State.phase == Protocol.Investment ? 2 : 44);
            for (int i = 0; i < UiRules.CompanyIds.Length; i++)
            {
                string id = UiRules.CompanyIds[i];
                var cell = UiKit.Rect(grid, "ShareCard_" + id);
                UiKit.Anchor(cell, i % 3 / 3f, i < 3 ? .5f : 0, (i % 3 + 1) / 3f, i < 3 ? 1 : .5f, 4, 4);
                BuildCompany(cell, id);
            }
            if (State.phase == Protocol.Selection)
            {
                finish = UiKit.Button(root, "매수 완료 · 다음 차례", 14, Palette.Accent, Color.white, () => controller.PassStockDraft());
                finish.name = "PassShareDraft";
                UiKit.Place((RectTransform)finish.transform, new Vector2(1, 0), new Vector2(1, 0), new Vector2(-4, 3), new Vector2(190, 34));
                if (Portfolio.augments.Contains("PRIORITY") && !Portfolio.priorityUsed)
                {
                    var priority = UiKit.Button(root, "선점 사용", 12, Palette.AccentSoft, Palette.Accent, () => controller.UseDraftPriority());
                    priority.name = "UseDraftPriority";
                    UiKit.Place((RectTransform)priority.transform, new Vector2(0, 0), new Vector2(0, 0), new Vector2(4, 3), new Vector2(110, 34));
                    int next = Array.FindIndex(State.draftOrder ?? Array.Empty<string>(), Math.Min(State.selectionIndex + 1, State.draftOrder?.Length ?? 0), id => id == controller.LocalPlayerId);
                    priority.interactable = !State.paused && next > State.selectionIndex + 1 && !controller.Store.HasPending(StockRules.Priority);
                }
            }
            else finish = null;
            RefreshCards();
            BuildEffects();
        }

        /// <summary>내 차례가 되면 배너가 올라왔다 사라지고, 마지막 3초에는 매수 화면 가장자리만 붉게 깜박인다.</summary>
        private void BuildEffects()
        {
            myTurnNow = State.phase == Protocol.Selection && State.currentPlayerId == controller.LocalPlayerId;
            lastPulseSecond = -1;
            urgency = null;
            if (State.phase != Protocol.Selection) return;

            // 주변 테두리 효과(마지막 3초 붉은 가장자리)는 쓰지 않음

            // 내 차례 알림도 가운데 큰 네모 배너 대신, 차례 줄 왼쪽 위의 주황 원으로만 표시한다.
        }

        /// <summary>매 프레임(선택 단계). 현재 차례 시간 막대를 줄이고, 3초 이하면 깜박임·초 단위 강조.</summary>
        public void Tick()
        {
            if (currentBar == null && urgency == null) return;
            if (State == null || State.phase != Protocol.Selection || State.developerMode || State.paused)
            {
                if (urgency != null) { urgency.SetLevel(0f); urgency.Update(); }
                return;
            }
            double remain = RemainingExact?.Invoke() ?? 0;
            float ratio = Mathf.Clamp01((float)(remain / StockRules.DraftSeconds));
            if (currentBar != null)
            {
                currentBar.rectTransform.anchorMax = new Vector2(ratio, 0);
                currentBar.color = ratio > .5f ? new Color32(0x10, 0xB9, 0x81, 0xFF) : ratio > .25f ? new Color32(0xD2, 0xB0, 0x82, 0xFF) : new Color32(0xFF, 0xFF, 0xFF, 0xFF); // 초록 → 회색 → 흰색
            }
            int sec = Mathf.CeilToInt((float)remain);
            bool hurry = remain > 0 && sec <= 3;
            if (hurry && sec != lastPulseSecond)
            {
                lastPulseSecond = sec;
                if (currentSlot != null) UiAnim.Pulse(currentSlot, 0f, 1.06f);
                if (myTurnNow && summary != null) UiAnim.Pulse(summary.rectTransform, 0f, 1.12f);
            }
            if (currentSlotText != null && currentSlotText.text.Contains("·"))
            {
                string head = currentSlotText.text.Split('<')[0];
                currentSlotText.text = head + "<size=12>" + (State.selectionIndex / 4 + 1) + "차 · " + (hurry ? "<color=#F2E6CC><b>" + sec + "초</b></color>" : sec + "초") + " · 지금</size>";
            }
            if (urgency != null)
            {
                urgency.SetLevel(hurry && myTurnNow ? 1f : 0f);
                urgency.Update();
            }
        }
        private void BuildOrderStrip()
        {
            var ids = State.draftOrder ?? Array.Empty<string>();
            currentBar = null; currentSlot = null; currentSlotText = null;
            int first = Math.Min(StockRules.DraftRounds - 1, State.selectionIndex / 4) * 4;
            for (int i = first; i < Math.Min(ids.Length, first + 4); i++)
            {
                bool current = i == State.selectionIndex && State.phase == Protocol.Selection;
                var panel = UiKit.Panel(root, "StockDraftSlot_" + i, current ? Palette.Maroon : Palette.Card, rounded: true);
                UiKit.AddFrame(panel, current ? Palette.MaroonBorder : Palette.CardBorder);
                panel.rectTransform.anchorMin = new Vector2((i - first) / 4f, 1); panel.rectTransform.anchorMax = new Vector2((i - first + 1) / 4f, 1);
                panel.rectTransform.offsetMin = new Vector2(3, -45); panel.rectTransform.offsetMax = new Vector2(-3, 0);
                var text = UiKit.Label(panel.transform, ids[i] + "  <size=12>" + (i / 4 + 1) + (State.developerMode ? "차 · 완료 시 진행" : "차 · 7초") + (current ? " · 지금" : "") + "</size>", 22, Palette.Player(ids[i]), TextAnchor.MiddleCenter, FontStyle.Bold);
                text.name = "StockDraftPlayer_" + i; UiKit.Stretch(text.rectTransform, 4, 1, 4, 1);
                if (current)
                {
                    // 현재 차례: 큰 네모 테두리 대신 왼쪽 위 주황 원 + 남은 시간 막대(초록→주황→빨강)
                    var dot = UiKit.Panel(panel.transform, "CurrentTurnDot", Palette.Accent);
                    dot.sprite = UiKit.Pill; dot.type = Image.Type.Simple; dot.preserveAspect = true;
                    UiKit.Place(dot.rectTransform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(8, -7), new Vector2(12, 12));
                    var track = UiKit.Panel(panel.transform, "DraftTimerTrack", Palette.Disabled, rounded: true);
                    track.rectTransform.anchorMin = Vector2.zero; track.rectTransform.anchorMax = new Vector2(1, 0);
                    track.rectTransform.offsetMin = new Vector2(8, 3); track.rectTransform.offsetMax = new Vector2(-8, 7);
                    currentBar = UiKit.Panel(track.transform, "DraftTimerBar", new Color32(0x10, 0xB9, 0x81, 0xFF), rounded: true);
                    currentBar.rectTransform.anchorMin = Vector2.zero; currentBar.rectTransform.anchorMax = Vector2.one;
                    currentBar.rectTransform.offsetMin = Vector2.zero; currentBar.rectTransform.offsetMax = Vector2.zero;
                    track.gameObject.SetActive(!State.developerMode);
                    currentSlot = dot.rectTransform; currentSlotText = text; // 마지막 몇 초 깜박임도 주황 원만
                    UiAnim.Pulse(dot.rectTransform, 0f, 1.6f);
                }
            }
        }
        private void BuildCompany(RectTransform cell, string id)
        {
            var panel = UiKit.Panel(cell, "ShareCardBackground", Palette.Card, rounded: true); UiKit.Stretch(panel.rectTransform);
            UiKit.AddFrame(panel, Palette.CardBorder);
            var r = panel.rectTransform;
            var card = new Card { PanelRect = r, InitialShares = targets.TryGetValue(id, out var initial) ? initial : Holding(id) }; cards[id] = card;
            // 1줄: 기업명·수량(왼쪽) | 실시간 수익률 배지 · 확대(오른쪽)   2줄: 잔여·플레이어별 보유   3줄~: 차트
            card.Heading = Label(r, "", 5, 22, 13); card.Heading.name = "ShareHeading_" + id;
            card.Heading.rectTransform.offsetMin = new Vector2(10, card.Heading.rectTransform.offsetMin.y);
            card.Heading.rectTransform.offsetMax = new Vector2(-56, card.Heading.rectTransform.offsetMax.y);
            card.Heading.horizontalOverflow = HorizontalWrapMode.Wrap;
            card.Heading.verticalOverflow = VerticalWrapMode.Truncate;
            card.Heading.lineSpacing = 1.8f; // 22px 높이에서 2줄 줄바꿈을 막고 1줄 BestFit 축소만 유도
            card.Heading.resizeTextForBestFit = true;
            card.Heading.resizeTextMinSize = 10;
            card.Heading.resizeTextMaxSize = 13;
            var expand = UiKit.Button(r, "확대↗", 10, Palette.AccentSoft, Palette.Accent, () => OpenPlan?.Invoke(id));
            expand.name = "ExpandShare_" + id;
            UiKit.Place((RectTransform)expand.transform, Vector2.one, Vector2.one, new Vector2(-6, -5), new Vector2(46, 22));
            var badge = UiKit.Panel(r, "MineBadge_" + id, Palette.Accent, rounded: true);
            card.MineBadge = badge.rectTransform;
            UiKit.Place(card.MineBadge, Vector2.one, Vector2.one, new Vector2(-56, -5), new Vector2(74, 22));
            card.MineBadgeText = UiKit.Label(badge.transform, "", 11, Palette.OnAccent, TextAnchor.MiddleCenter, FontStyle.Bold);
            UiKit.Stretch(card.MineBadgeText.rectTransform);
            card.MineBadge.gameObject.SetActive(false);
            // 실시간 보유 수익률 배지 (확대 버튼 바로 왼쪽, 글자 길이에 맞춰 가로폭 동적 조정)
            var pnlBg = UiKit.Panel(r, "PnlBadge_" + id, new Color32(0x14, 0x45, 0x29, 0xEE), rounded: true);
            card.PnlBadge = pnlBg.rectTransform;
            card.PnlBadgeBg = pnlBg;
            UiKit.Place(card.PnlBadge, Vector2.one, Vector2.one, new Vector2(-56, -5), new Vector2(96, 22));
            card.PnlBadgeText = UiKit.Label(pnlBg.transform, "", 10, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
            card.PnlBadgeText.horizontalOverflow = HorizontalWrapMode.Wrap;
            card.PnlBadgeText.verticalOverflow = VerticalWrapMode.Truncate;
            card.PnlBadgeText.lineSpacing = 1.8f;
            card.PnlBadgeText.resizeTextForBestFit = true;
            card.PnlBadgeText.resizeTextMinSize = 8;
            card.PnlBadgeText.resizeTextMaxSize = 10;
            UiKit.Stretch(card.PnlBadgeText.rectTransform, 4, 1, 4, 1);
            card.PnlBadge.gameObject.SetActive(false);
            card.TradeMarker = UiKit.Label(r, "", 11, Palette.Text, TextAnchor.MiddleCenter, FontStyle.Bold);
            card.TradeMarker.name = "TradeMarker_" + id;
            UiKit.Place(card.TradeMarker.rectTransform, Vector2.one, Vector2.one, new Vector2(-56, -5), new Vector2(60, 22));
            card.TradeMarker.gameObject.SetActive(false);
            card.Owners = Label(r, "", 30, 18, 12); card.Owners.name = "ShareOwners_" + id;
            card.Owners.rectTransform.offsetMin = new Vector2(10, card.Owners.rectTransform.offsetMin.y);
            card.Owners.horizontalOverflow = HorizontalWrapMode.Wrap; card.Owners.verticalOverflow = VerticalWrapMode.Truncate;
            card.Owners.resizeTextForBestFit = true; card.Owners.resizeTextMinSize = 8; card.Owners.resizeTextMaxSize = 12;
            card.Frame = panel.gameObject.AddComponent<Outline>();
            card.Frame.effectColor = Palette.Accent; card.Frame.effectDistance = new Vector2(3, -3); card.Frame.enabled = false;
            card.TradableDot = UiKit.Panel(r, "TradableDot_" + id, Color.white);
            card.TradableDot.sprite = UiKit.Pill; card.TradableDot.type = Image.Type.Simple; card.TradableDot.preserveAspect = true;
            UiKit.Place(card.TradableDot.rectTransform, new Vector2(0, 1), new Vector2(0, 1), new Vector2(6, -12), new Vector2(8, 8));
            card.TradableDot.gameObject.SetActive(false);
            var chartRoot = UiKit.Rect(r, "TradeChart_" + id); UiKit.Stretch(chartRoot, 8, 53, 8, State.phase == Protocol.Investment ? 110 : State.phase != Protocol.Selection ? 8 : 54);
            card.Chart = chartRoot.gameObject.AddComponent<BarChartGraphic>(); card.Chart.SetInteractive(true);
            UiKit.Click(chartRoot.gameObject, () => OpenPlan?.Invoke(id));
            card.Shade = UiKit.Panel(r, "NotOwnedShade_" + id, new Color(0f, 0f, 0f, 0.66f), rounded: true);
            UiKit.Stretch(card.Shade.rectTransform, 0, 30, 0, 0);
            var shadeText = UiKit.Label(card.Shade.transform, "미보유 · 이번 턴 매매 불가", 14, Palette.SubText, TextAnchor.MiddleCenter, FontStyle.Bold);
            UiKit.Stretch(shadeText.rectTransform);
            card.Shade.gameObject.SetActive(false);
            if (State.phase == Protocol.Investment) BuildLiveControls(r, card, id);
            if (State.phase != Protocol.Selection && State.phase != Protocol.Investment) return;
            if (id == "BANK") { if (State.phase == Protocol.Selection) BuildBankSlots(r, card); return; }
            if (State.phase == Protocol.Investment)
            {
                // 실시간 매매 중 20/20주 매진 시 차트 위에 쾅 찍히는 매진 도장
                var stampBox = UiKit.Panel(r, "LiveSoldOut_" + id, new Color32(0x7F, 0x1D, 0x1D, 0xCC), rounded: true);
                UiKit.Place(stampBox.rectTransform, new Vector2(.5f, .5f), new Vector2(.5f, .5f), new Vector2(0, 14), new Vector2(96, 30));
                stampBox.rectTransform.localEulerAngles = new Vector3(0, 0, -7f);
                card.LiveStamp = UiKit.Label(stampBox.transform, "매진", 15, new Color32(0xFE, 0xE2, 0xE2, 0xFF), TextAnchor.MiddleCenter, FontStyle.Bold);
                UiKit.Stretch(card.LiveStamp.rectTransform);
                stampBox.gameObject.SetActive(false);
            }
            card.Inventory = UiKit.Rect(r, "ShareInventory_" + id);
            card.Inventory.anchorMin = Vector2.zero; card.Inventory.anchorMax = new Vector2(1, 0);
            float inventoryBottom = State.phase == Protocol.Investment ? 82 : 22;
            card.Inventory.offsetMin = new Vector2(8, inventoryBottom); card.Inventory.offsetMax = new Vector2(-8, inventoryBottom + 22);
            card.Units = new Image[StockRules.Supply];
            for (int i = 0; i < card.Units.Length; i++)
            {
                card.Units[i] = UiKit.Panel(card.Inventory, "ShareUnit_" + id + "_" + i, Palette.Disabled);
                UiKit.Anchor(card.Units[i].rectTransform, i / (float)StockRules.Supply, 0, (i + 1) / (float)StockRules.Supply, 1, 1, 1);
                card.Units[i].raycastTarget = false;
            }
            // 5칸마다 구분선과 숫자(5·10·15·20)
            for (int k = 5; k <= StockRules.Supply; k += 5)
            {
                float x = k / (float)StockRules.Supply;
                if (k < StockRules.Supply)
                {
                    var sep = UiKit.Panel(card.Inventory, "ShareMark_" + k, Palette.Text);
                    sep.rectTransform.anchorMin = new Vector2(x, 0); sep.rectTransform.anchorMax = new Vector2(x, 1);
                    sep.rectTransform.offsetMin = new Vector2(-1, -3); sep.rectTransform.offsetMax = new Vector2(1, 3);
                    sep.raycastTarget = false;
                }
                var mark = UiKit.Label(card.Inventory, k.ToString(), 11, Palette.SubText, TextAnchor.UpperCenter, FontStyle.Bold);
                mark.name = "ShareMarkLabel_" + k;
                UiKit.Place(mark.rectTransform, new Vector2(x, 0), new Vector2(k == StockRules.Supply ? 1f : .5f, 1), new Vector2(0, -3), new Vector2(26, 14));
            }
            // 투자 결정에서는 실시간 현황만 보여 주고 매수 슬라이더는 만들지 않는다.
            if (State.phase == Protocol.Investment) return;
            card.Stamp = UiKit.Label(r, "매진", 30, new Color32(0xFF, 0xFF, 0xFF, 0xD0), TextAnchor.MiddleCenter, FontStyle.Bold);
            card.Stamp.name = "SoldOutStamp_" + id;
            UiKit.Place(card.Stamp.rectTransform, new Vector2(.5f, .5f), new Vector2(.5f, .5f), new Vector2(0, 6), new Vector2(140, 50));
            card.Stamp.rectTransform.localRotation = Quaternion.Euler(0, 0, 12);
            card.Stamp.gameObject.SetActive(false);
            card.SliderRoot = UiKit.Rect(card.Inventory, "ShareSlider_" + id);
            var hit = UiKit.Panel(card.SliderRoot, "HitArea", Color.clear, raycast: true); UiKit.Stretch(hit.rectTransform, 0, -4, 0, -4);
            var handle = UiKit.Panel(card.SliderRoot, "Handle", Palette.Text, rounded: true, raycast: true);
            handle.rectTransform.sizeDelta = new Vector2(5, 4);
            card.Count = UiKit.Label(handle.transform, "", 11, Palette.Text, TextAnchor.LowerCenter, FontStyle.Bold);
            card.Count.name = "ShareCount_" + id;
            UiKit.Place(card.Count.rectTransform, new Vector2(.5f, 1), new Vector2(.5f, 0), new Vector2(0, 14), new Vector2(54, 14));
            var trigger = card.SliderRoot.gameObject.AddComponent<EventTrigger>();
            card.Slider = card.SliderRoot.gameObject.AddComponent<Slider>(); card.Slider.minValue = 0; card.Slider.wholeNumbers = true;
            card.Slider.handleRect = handle.rectTransform; card.Slider.targetGraphic = handle; card.Slider.transition = Selectable.Transition.None;
            var down = new EventTrigger.Entry { eventID = EventTriggerType.PointerDown };
            down.callback.AddListener(_ => { if (Editable) draggingCompany = id; }); trigger.triggers.Add(down);
            var up = new EventTrigger.Entry { eventID = EventTriggerType.PointerUp };
            up.callback.AddListener(_ => { draggingCompany = null; Commit(id); }); trigger.triggers.Add(up);
            card.Slider.onValueChanged.AddListener(value => {
                if (!Editable) return;
                int own = Holding(id), other = OtherShares(id);
                int cap = Math.Min(Portfolio.LimitFor(id), Math.Min(20 - other, own + Math.Min(Portfolio.draftSharesRemaining, Portfolio.CashSlots)));
                targets[id] = Math.Max(0, Math.Min(Mathf.RoundToInt(value), cap));
                card.Slider.SetValueWithoutNotify(targets[id]); RefreshCards(false);
                if (draggingCompany != id) Commit(id);
            });
        }
        /// <summary>BANK는 직접 사지 않는다(자동 예금). 내 30칸 중 기업에 쓰지 않은 칸이 BANK로 들어가는 모습을 보여 준다.</summary>
        private void BuildBankSlots(RectTransform r, Card card)
        {
            int total = Math.Max(1, (Portfolio?.usedSlots ?? 0) + (Portfolio?.CashSlots ?? StockRules.Slots));
            var bar = UiKit.Rect(r, "BankSlots");
            bar.anchorMin = Vector2.zero; bar.anchorMax = new Vector2(1, 0);
            bar.offsetMin = new Vector2(8, 22); bar.offsetMax = new Vector2(-8, 40);
            card.BankUnits = new Image[total];
            for (int i = 0; i < total; i++)
            {
                card.BankUnits[i] = UiKit.Panel(bar, "BankUnit_" + i, Palette.Disabled);
                UiKit.Anchor(card.BankUnits[i].rectTransform, i / (float)total, 0, (i + 1) / (float)total, 1, 1, 1);
                card.BankUnits[i].raycastTarget = false;
            }
            card.BankLabel = UiKit.Label(r, "", 12, Palette.Text, TextAnchor.MiddleLeft);
            card.BankLabel.name = "BankAutoDeposit";
            card.BankLabel.rectTransform.anchorMin = Vector2.zero; card.BankLabel.rectTransform.anchorMax = new Vector2(1, 0);
            card.BankLabel.rectTransform.offsetMin = new Vector2(10, 3); card.BankLabel.rectTransform.offsetMax = new Vector2(-8, 21);
        }

        private void RefreshBank(Card card)
        {
            if (card.BankUnits == null || Portfolio == null) return;
            int total = card.BankUnits.Length;
            // 드래그 중이면 고르는 수량을 바로 반영(서버 확정 전 미리보기)
            int used = 0;
            foreach (var pair in targets) if (pair.Key != "BANK") used += pair.Value;
            used = Math.Max(0, Math.Min(total, used));
            int cash = total - used;
            Color gold = new Color32(0xD2, 0xB0, 0x82, 0xFF);
            Color invested = Palette.Player(controller.LocalPlayerId);
            invested.a = 0.35f;
            for (int i = 0; i < total; i++) card.BankUnits[i].color = i < used ? invested : gold;
            card.BankLabel.text = "<color=#E0D2B4><b>자동 예금</b></color> · " + (State.swapTurn ? MeName + " 계좌" : "내") + " BANK <b>" + cash + "</b>/" + total + "칸  <size=11><color=#B39C74>기업을 덜 살수록 늘어납니다</color></size>";
        }

        private int OtherShares(string id) => State.shareMarket?.FirstOrDefault(c => c.companyId == id)?.owners?.Where(v => v.playerId != Me)
            .Sum(v => v.shares + v.reserved) ?? 0;
        private void BuildLiveControls(RectTransform parent, Card card, string id)
        {
            {
                // [실험] 풀베팅: 하단 지분 막대 오른쪽 옆(종목명·차트·수익률 배지 가림 없음). 1번 클릭으로 즉시 발동.
                card.Leverage = UiKit.Button(parent, "레버리지 ×4", 10, Palette.Maroon, Palette.MaroonText, () =>
                {
                    if (!LeverageRules.CanUse(State, Portfolio, id)) return;
                    if (card.PanelRect != null)
                    {
                        UiAnim.Pulse(card.PanelRect, 0f, 1.04f);
                        FloatingCardTagFx.SpawnHeader(card.PanelRect, "×" + LeverageRules.Multiplier + " 풀베팅!", new Color32(0xF5, 0x9E, 0x0B, 0xFF));
                    }
                    controller.UseLeverage(id);
                });
                card.Leverage.name = "Leverage_" + id;
                card.LeverageText = card.Leverage.GetComponentInChildren<Text>();
                UiKit.Place((RectTransform)card.Leverage.transform, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-8f, 82f), new Vector2(82f, 22f));
                card.Leverage.gameObject.SetActive(false);
            }
            var controls = UiKit.Rect(parent, "LiveOrders_" + id);
            controls.anchorMin = Vector2.zero; controls.anchorMax = new Vector2(1, 0);
            controls.offsetMin = new Vector2(4, 2); controls.offsetMax = new Vector2(-4, 62);
            card.Position = UiKit.Label(controls, "", 12, Palette.Text, TextAnchor.MiddleCenter);
            UiKit.Anchor(card.Position.rectTransform, .12f, .5f, .88f, 1, 1, 1);
            card.Actions = new Button[6];
            string[] labels = { "모두 매수", "매수", "청산", "모두 청산", "−", "+" };
            for (int i = 0; i < labels.Length; i++)
            {
                int action = i;
                var button = UiKit.Button(controls, labels[i], 12, Palette.AccentSoft, Palette.Accent, () =>
                {
                    var h = Portfolio.holdings.First(v => v.companyId == id);
                    var market = State.shareMarket.First(c => c.companyId == id);
                    int active = h.activeShares;
                    bool shortMode = StockRules.CanShort(Portfolio.augments, id);
                    int freeBuy = Portfolio.AvailableToBuy(market);
                    int freeShort = Portfolio.AvailableToShort(market);
                    int maxQty = shortMode
                        ? Math.Max(-active, -active + freeShort)
                        : Math.Max(active, active + freeBuy);
                    if (action >= 4) {
                        card.Quantity = Mathf.Clamp(card.Quantity + (action == 4 ? -1 : 1), 1, Math.Max(1, maxQty));
                        RefreshCards(); return;
                    }
                    int target;
                    if (shortMode)
                    {
                        // 하락장 탐색기(하락 전용): 왼쪽(0,1)=매도 진입(-N), 오른쪽(2,3)=청산(0으로 복귀)
                        if (action == 0) target = active - freeShort;
                        else if (action == 1) target = active - card.Quantity;
                        else if (action == 2) target = Math.Min(0, active + card.Quantity);
                        else target = 0;
                    }
                    else
                    {
                        // 일반 증강: 왼쪽(0,1)=매수 진입(+N), 오른쪽(2,3)=청산(0으로 복귀)
                        if (action == 0) target = active + freeBuy;
                        else if (action == 1) target = active + card.Quantity;
                        else if (action == 2) target = Math.Max(0, active - card.Quantity);
                        else target = 0;
                    }
                    card.LiveTradeDirection = target > active ? 1 : target < active ? -1 : card.LiveTradeDirection;
                    int delta = target - active;
                    if (delta != 0 && card.PanelRect != null)
                    {
                        // 클릭 타격감: 카드 펀치 펄스 + 차트를 가리지 않는 헤더 미니 체결 칩
                        UiAnim.Pulse(card.PanelRect, 0f, 1.032f);
                        bool isEnter = shortMode ? delta < 0 : delta > 0;
                        string tag = shortMode
                            ? (delta < 0 ? "▼ " + (-delta) + "주 매도" : "▲ " + delta + "주 청산")
                            : (delta > 0 ? "▲ +" + delta + "주 매수" : "▼ " + (-delta) + "주 청산");
                        Color burstColor = (shortMode ? !isEnter : isEnter) ? Palette.Good : Palette.Bad;
                        FloatingCardTagFx.SpawnHeader(card.PanelRect, tag, burstColor);
                    }
                    card.LiveTradeAt = Time.unscaledTime;
                    RefreshCards(false);
                    controller.SetStockPosition(id, target);
                });
                button.name = "LiveOrder_" + id + "_" + i;
                card.Actions[i] = button;
                float x = i == 4 ? 0 : i == 5 ? .88f : i * .25f;
                var brt = (RectTransform)button.transform;
                UiKit.Anchor(brt, x, i < 4 ? 0 : .5f, x + (i < 4 ? .25f : .12f), i < 4 ? .5f : 1, 2, 1);
                // 진입 그룹(0,1)과 청산 그룹(2,3) 사이에 미세 여백을 두어 실수 클릭 방지
                if (i == 1) brt.offsetMax = new Vector2(-4f, brt.offsetMax.y);
                else if (i == 2) brt.offsetMin = new Vector2(4f, brt.offsetMin.y);
            }
        }

        /// <summary>[실험] 풀베팅 버튼: 쓸 수 있으면 "레버리지 ×4", 건 기업이면 현재 누적 수익률·청산 표시, 그 외에는 숨김.</summary>
        private bool RefreshLeverage(Card card, string id)
        {
            if (card.Leverage == null) return false;
            string label = LeverageRules.Label(Portfolio, id);
            bool usable = LeverageRules.CanUse(State, Portfolio, id) && !controller.Store.HasPending(LeverageRules.Use);
            bool show = State.phase == Protocol.Investment && (label != "" || usable);
            card.Leverage.gameObject.SetActive(show);
            if (!show) return false;
            card.Leverage.interactable = usable;
            int remain = LeverageRules.RemainingUses(Portfolio);
            card.LeverageText.text = label != "" ? label : "풀베팅 ×" + LeverageRules.Multiplier + " (" + remain + ")";
            card.LeverageText.color = label == "" ? Palette.MaroonText : Portfolio.leverageLiquidated ? Palette.DisabledText : Palette.ForBps(Portfolio.leverageReturnBps);
            return true;
        }
        private void Commit(string id)
        {
            if (Editable && targets[id] != Holding(id)) controller.TradeShares(new[] { new ShareOrder { companyId = id, targetShares = targets[id] } });
            else RefreshCards();
        }
        private void RefreshCards(bool synchronize = true)
        {
            bool pending = controller.Store.HasPending(StockRules.Trade);
            if (synchronize && !pending && draggingCompany == null)
                foreach (var id in UiRules.CompanyIds) targets[id] = Holding(id);
            if (summary != null) summary.text = State.phase == Protocol.Selection
                ? (Editable ? "내 차례 · 남은 매수 " + Portfolio.draftSharesRemaining + "/15주" : pending ? "매수 처리 중" : LiveScreenModels.Name(State, State.currentPlayerId) + " 차례") + " · 보유 " + Portfolio.usedSlots + "/30주 · BANK " + Portfolio.CashSlots + "주"
                : State.phase == Protocol.Info ? "정보 탐색 · 차트를 누르면 크게 볼 수 있습니다."
                : State.phase == Protocol.Investment && State.swapTurn ? "<color=#EF4444><b>교환 턴</b></color> · <b>" + MeName + " 계좌</b> 조종 중 · <b>" + StockRules.CurrentDay(State, Portfolio) + "/30일차</b> · 보유 " + Portfolio.usedSlots + "/30칸"
                : State.phase == Protocol.Investment ? (State.leverageCount > 0 ? "<color=#EF4444><b>레버리지 " + (State.leverageCompanies != null && State.leverageCompanies.Length > 0 ? "[" + string.Join(", ", State.leverageCompanies.Distinct()) + "]" : State.leverageCount + "명") + "</b></color> · " : "")
                    + "실시간 매매 · <b>" + StockRules.CurrentDay(State, Portfolio) + "/30일차</b> · 보유 <b>" + Portfolio.usedSlots + "/30칸</b> (현금 " + Portfolio.CashSlots + "칸)"
                : "확정된 기업별 주식 현황 · 차트를 눌러 확인하세요.";
            foreach (var pair in cards)
            {
                string id = pair.Key; var card = pair.Value;
                var company = State.shareMarket?.FirstOrDefault(c => c.companyId == id);
                var owners = company?.owners ?? Array.Empty<ShareOwner>();
                int used = owners.Sum(o => Math.Abs(o.shares) + o.reserved), total = company?.totalShares ?? (id == "BANK" ? StockRules.BankSupply : StockRules.Supply);
                string tag = id == "BANK" ? "" : used >= total ? "  <color=#F2E6CC><b>매진</b></color>" : total - used <= 4 ? "  <color=#F2E6CC>품절 임박</color>" : "";
                card.Heading.text = "<b>" + id + "</b> · " + used + "/" + total + "주" + tag;
                // 진입·청산 단계: 내가 보유한(매매 가능한) 기업 강조, 미보유는 흐리게
                bool investing = State.phase == Protocol.Investment && !controller.Store.OrderLocked;
                bool tradingOpen = investing && (Portfolio?.processedDay ?? 0) < 30;
                int mine = Portfolio?.holdings?.Where(h => h.companyId == id).Sum(h => Math.Abs(h.shares)) ?? 0;
                int availableToBuy = Portfolio.AvailableToBuy(company);
                int availableToShort = Portfolio.AvailableToShort(company);
                bool canShort = StockRules.CanShort(Portfolio.augments, id);
                bool tradable = tradingOpen && (mine > 0 || availableToBuy > 0 || availableToShort > 0);
                if (card.Actions != null) {
                    var hold = Portfolio.holdings.First(h => h.companyId == id);
                    int active = hold.activeShares;
                    int absActive = Math.Abs(active);
                    int free = availableToBuy;
                    bool shortMode = canShort;
                    bool shortLiquidated = shortMode && hold.shortLiquidated;
                    int limit = shortMode
                        ? Math.Max(absActive, absActive + availableToShort)
                        : Math.Max(active, active + free);
                    card.Quantity = Mathf.Clamp(card.Quantity, 1, Math.Max(1, limit));
                    card.Position.text = shortLiquidated
                        ? "<color=#FF6B6B><b>강제 종료 (투자금 손실 -50%)</b></color> · 이번 턴 재매도 불가"
                        : shortMode
                            ? "<color=#FF6B6B>매도 " + absActive + "주</color> · 매도 가능 " + availableToShort + " · 주문 " + card.Quantity + "주"
                            : "보유 " + active + " · 매수 가능 " + free + " · 주문 " + card.Quantity + "주";
                    bool enabled = tradable && !State.paused && !controller.Store.HasPending(StockRules.Position);
                    bool[] available = shortMode
                        ? new[] { availableToShort > 0, availableToShort >= card.Quantity, absActive >= card.Quantity, absActive > 0, card.Quantity > 1, card.Quantity < limit }
                        : new[] { free > 0, free >= card.Quantity, active >= card.Quantity, active > 0, card.Quantity > 1, card.Quantity < limit };
                    string[] btnLabels = shortMode
                        ? new[] { "모두 매도", "매도", "청산", "모두 청산" }
                        : new[] { "모두 매수", "매수", "청산", "모두 청산" };
                    // 코인 거래소 스타일 3D 입체 색상: 일반(매수 초록 · 청산 빨강) ↔ 하락장 탐색기(매도 빨강 · 청산 초록)
                    Color greenFace = new Color32(0x1A, 0xB3, 0x6E, 0xFF), greenHover = new Color32(0x24, 0xC9, 0x7E, 0xFF),
                          greenDis = new Color32(0x24, 0x47, 0x37, 0xFF), greenDisText = new Color32(0x84, 0xB3, 0x9B, 0xFF);
                    Color redFace = new Color32(0xE5, 0x45, 0x52, 0xFF), redHover = new Color32(0xF2, 0x5C, 0x68, 0xFF),
                          redDis = new Color32(0x4E, 0x26, 0x2C, 0xFF), redDisText = new Color32(0xC4, 0x8D, 0x94, 0xFF);
                    for (int i = 0; i < 4; i++) {
                        bool left = i < 2;
                        bool green = shortMode ? !left : left;
                        if (green) UiKit.SetTradeButton(card.Actions[i], btnLabels[i], enabled && available[i], greenFace, greenHover, greenDis, greenDisText);
                        else UiKit.SetTradeButton(card.Actions[i], btnLabels[i], enabled && available[i], redFace, redHover, redDis, redDisText);
                    }
                    card.Actions[4].interactable = enabled && available[4];
                    card.Actions[5].interactable = enabled && available[5];
                }
                var myHolding = Portfolio?.holdings?.FirstOrDefault(h => h.companyId == id);
                int activeHeld = myHolding?.activeShares ?? 0;
                bool hasLivePosition = investing && activeHeld != 0;
                bool hasPnlBadge = investing && myHolding != null && (activeHeld != 0 || myHolding.liveProfit != 0);
                float pnlBadgeWidth = 0f;
                if (card.PnlBadge != null)
                {
                    card.PnlBadge.gameObject.SetActive(hasPnlBadge);
                    if (hasPnlBadge)
                    {
                        int bps = myHolding.liveReturnBps;
                        long pnl = myHolding.liveProfit;
                        bool pos = bps > 0 || (bps == 0 && pnl > 0);
                        bool neg = bps < 0 || (bps == 0 && pnl < 0);
                        card.PnlBadgeBg.color = pos ? new Color32(0x14, 0x4A, 0x2B, 0xF0)
                            : neg ? new Color32(0x5C, 0x1A, 0x22, 0xF0) : new Color32(0x36, 0x28, 0x1B, 0xEE);
                        card.PnlBadgeText.color = pos ? new Color32(0x5C, 0xF2, 0x8F, 0xFF)
                            : neg ? new Color32(0xFC, 0xA5, 0xA5, 0xFF) : Palette.Text;
                        string pct = (bps >= 0 ? "+" : "") + (bps / 100f).ToString("0.0") + "%";
                        card.PnlBadgeText.text = pct + " " + FormatCompactProfit(pnl);
                        pnlBadgeWidth = Mathf.Clamp(card.PnlBadgeText.preferredWidth + 14f, 56f, 108f);
                        card.PnlBadge.sizeDelta = new Vector2(pnlBadgeWidth, 22f);
                        if (bps != card.LastLiveReturnBps)
                        {
                            card.LastLiveReturnBps = bps;
                            UiAnim.Pulse(card.PnlBadge, 0f, 1.15f);
                        }
                    }
                    else card.LastLiveReturnBps = 0;
                }

                // 보유 중인 기업만 뚜렷한 테두리·점으로 강조 (6개 전부 흰 점 제거)
                int draft = card.InitialShares;
                bool hasDraft = targets.TryGetValue(id, out draft);
                bool draftChanged = card.Slider != null && hasDraft && draft != card.InitialShares;
                float liveElapsed = Time.unscaledTime - card.LiveTradeAt;
                bool liveChanged = card.Slider == null && card.LiveTradeDirection != 0 && liveElapsed >= 0f && liveElapsed < LiveTradeFadeSeconds;
                if (card.Slider == null && !liveChanged) card.LiveTradeDirection = 0;
                bool changed = draftChanged || liveChanged;
                bool buy = draftChanged ? draft > card.InitialShares : card.LiveTradeDirection > 0;
                Color tradeColor = buy ? Palette.Good : Palette.Bad;
                if (liveChanged)
                {
                    if (card.TradeFade == null) card.TradeFade = card.Frame.gameObject.AddComponent<TradeFlashFade>();
                    card.TradeFade.StartFade(card.Frame, hasPnlBadge ? null : card.TradeMarker, tradeColor, canShort ? (buy ? "▲ 청산" : "▼ 매도") : (buy ? "▲ 매수" : "▼ 청산"),
                        card.LiveTradeAt, LiveTradeFadeSeconds, () => card.LiveTradeDirection = 0);
                }
                else
                {
                    card.TradeFade?.StopFade();
                    card.Frame.enabled = draftChanged;
                    card.Frame.effectColor = tradeColor;
                    card.Frame.effectDistance = draftChanged ? new Vector2(3, -3) : Vector2.zero;
                    if (card.TradeMarker != null)
                    {
                        card.TradeMarker.gameObject.SetActive(draftChanged && !hasPnlBadge);
                        card.TradeMarker.text = buy ? "▲ 매수" : "▼ 매도";
                        card.TradeMarker.color = tradeColor;
                    }
                }
                card.MineBadge.gameObject.SetActive(false);
                card.TradableDot.gameObject.SetActive(hasLivePosition);
                if (hasLivePosition) card.TradableDot.color = activeHeld > 0 ? Palette.Good : Palette.Bad;
                card.Shade.gameObject.SetActive(false);
                card.Heading.rectTransform.offsetMin = new Vector2(hasLivePosition ? 18 : 10, card.Heading.rectTransform.offsetMin.y);
                bool leverageShown = RefreshLeverage(card, id);
                if (card.Inventory != null && State.phase == Protocol.Investment)
                    card.Inventory.offsetMax = new Vector2(leverageShown ? -94f : -8f, card.Inventory.offsetMax.y);
                float rightReserve = hasPnlBadge ? -(56f + pnlBadgeWidth + 4f) : (draftChanged ? -120f : -56f);
                card.Heading.rectTransform.offsetMax = new Vector2(rightReserve, card.Heading.rectTransform.offsetMax.y);
                card.Owners.text = string.Join("  ", owners.Select(o => "<color=#" + ColorUtility.ToHtmlStringRGB(Palette.Player(o.playerId)) + ">" + LiveScreenModels.Name(State, o.playerId) + " " + (o.shares < 0 ? "▼" + (-o.shares) : "■" + (o.shares + o.reserved)) + "</color>"));
                if (State.phase == Protocol.Investment && id != "BANK")
                {
                    int rem = Math.Max(0, total - used);
                    string remText = rem == 0 ? "<color=#EF4444><b>매진(0/" + total + ")</b></color>"
                        : rem <= 4 ? "<color=#FF8A3D><b>품절 임박 " + rem + "/" + total + "주</b></color>"
                        : "잔여 " + rem + "/" + total + "주";
                    card.Owners.text = remText + "  ·  " + card.Owners.text;
                }
                // 경쟁자 실시간 체결 플로팅 알림 (다른 플레이어가 이 종목을 사고팔 때 카드 위에 즉시 표시)
                var fills = company?.fills;
                int fillCount = fills?.Length ?? 0;
                if (investing && card.LastFillCount >= 0 && fillCount > card.LastFillCount && card.PanelRect != null)
                {
                    var latest = fills[fillCount - 1];
                    if (latest.playerId != Me && latest.quantity != 0)
                    {
                        string actor = LiveScreenModels.Name(State, latest.playerId);
                        string act = latest.quantity > 0 ? "+" + latest.quantity + "주" : "-" + (-latest.quantity) + "주";
                        FloatingCardTagFx.SpawnHeader(card.PanelRect, actor + " " + act, Palette.Player(latest.playerId));
                    }
                }
                card.LastFillCount = fillCount;
                var visible = controller.Store.View?.companies?.FirstOrDefault(c => c.companyId == id);
                var revealed = controller.Store.RevealedTurn == State.turn ? controller.Store.Revealed?.FirstOrDefault(c => c.companyId == id) : null;
                card.Chart.SetData(DailyBarModel.Build(visible, revealed));
                card.Chart.SetTrendThroughDay(revealed != null ? 30 : State.phase == Protocol.Investment ? Portfolio?.processedDay : (int?)null);
                card.Chart.SetCurrentDay(StockRules.CurrentDay(State, Portfolio));
                // 체결 표시는 확대 차트에서만 보여 주어 작은 카드 차트가 복잡해지지 않게 합니다.
                card.Chart.SetFills(null);
                card.Chart.ShowTradeLabels = false; // 예약 구간은 띠만(시가·종가 글자 없음)
                int? currentClose = null;
                if (investing && Portfolio != null) {
                    currentClose = InformationWindowRules.KnownDays(visible)[Math.Max(0, Math.Min(30, Portfolio.processedDay))];
                    card.Heading.text = "<b>" + id + "</b> " + (currentClose.HasValue ? (10000 + currentClose.Value).ToString("N0") : "—");
                }
                if (revealed != null) card.Chart.ClearTradeOverlays(); // 시장 공개·투자 결과: 진입·청산·수익률 표시 없이 주가만
                else card.Chart.SetTradeIntervals(controller.Store.TradePlans.ChartIntervals(controller.Store.View, State.turn, id, controller.Store.OrderLocked), !controller.Store.OrderLocked);
                card.Chart.ShowAverageEntry(State, Portfolio, id, revealed != null, currentClose); // 진입가 점선 + 현재가 실선
                if (card.BankUnits != null) RefreshBank(card);
                if (card.Units == null) continue;
                var colors = owners.Where(o => o.playerId != Me).OrderBy(o => o.playerId)
                    .SelectMany(o => Enumerable.Repeat(Palette.Player(SwapRules.DisplayPlayer(State, o.playerId)), Math.Max(0, Math.Abs(o.shares) + o.reserved))).ToList();
                int other = Math.Min(20, colors.Count);
                int ownUnits = card.Slider != null ? targets[id] : owners.Where(o => o.playerId == Me).Sum(o => Math.Abs(o.shares) + o.reserved);
                colors.AddRange(Enumerable.Repeat(Palette.Player(controller.LocalPlayerId), Math.Max(0, ownUnits)));
                Color empty = new Color32(0x40, 0x35, 0x27, 0xFF);
                bool first = card.LastColors == null;
                if (first) card.LastColors = new Color[card.Units.Length];
                for (int i = 0; i < card.Units.Length; i++)
                {
                    var c = i < colors.Count ? colors[i] : empty;
                    if (!first && card.LastColors[i] != c)
                        UiAnim.Pulse(card.Units[i].rectTransform, 0f, 1.45f); // 변동된 지분 칸 톡 튀어오르기
                    card.Units[i].color = c; card.LastColors[i] = c;
                }
                bool soldOut = used >= total;
                if (card.LiveStamp != null)
                {
                    var stampGo = card.LiveStamp.transform.parent.gameObject;
                    stampGo.SetActive(soldOut);
                    if (soldOut && !card.WasSoldOut && !first)
                    {
                        UiAnim.Pulse((RectTransform)stampGo.transform, 0f, 1.45f);
                        UiSound.Play(UiSound.Kind.Warning);
                    }
                    card.WasSoldOut = soldOut;
                }
                if (card.Slider == null) continue;
                card.Stamp.gameObject.SetActive(soldOut);
                if (soldOut && !card.WasSoldOut && !first) UiAnim.Pulse(card.Stamp.rectTransform, 0.1f, 1.35f);
                card.WasSoldOut = soldOut;
                card.Count.text = targets[id] > 0 ? (State.swapTurn ? MeName + " " : "내 ") + targets[id] + "주" : "";
                card.Count.color = Palette.Player(controller.LocalPlayerId);
                card.SliderRoot.anchorMin = new Vector2(other / 20f, 0); card.SliderRoot.anchorMax = Vector2.one;
                card.SliderRoot.offsetMin = Vector2.zero; card.SliderRoot.offsetMax = Vector2.zero;
                card.Slider.maxValue = Math.Max(1, 20 - other); card.Slider.SetValueWithoutNotify(targets[id]);
                card.Slider.interactable = Editable && other < 20 && (Holding(id) > 0 || Portfolio.draftSharesRemaining > 0 && Portfolio.CashSlots > 0);
            }
            if (finish != null) finish.interactable = Editable;
        }
        private void BuildAugments()
        {
            Label(root, "증강 선택 · 1개 보유 · 매 턴 교체 · 고른 증강은 다시 안 나옴", 0, 40, 20);
            Label(root, "카드마다 1회 다시 뽑기 · 최대 6개 후보 확인 · 최종 1개 선택", 42, 35, 13);
            // 증강 카드 아래 가운데: 차트를 보면서 고를 수 있게 차트 창으로 잠깐 넘어가는 버튼(선택 시간은 계속 흐른다)
            var chart = UiKit.Button(root, "차트 보기 ▶", 13, Palette.AccentSoft, Palette.Accent, () => ShowChart?.Invoke());
            chart.name = "AugmentShowChart";
            UiKit.Place((RectTransform)chart.transform, new Vector2(.5f, 0), new Vector2(.5f, 0), new Vector2(0, 1), new Vector2(150, 27));
            if (Portfolio.augmentChosen) { Label(root, "선택 완료 · 다른 플레이어를 기다리는 중입니다.", 100, 100, 18); return; }
            var choices = (Portfolio.candidates ?? new string[0]).Where(c => !string.IsNullOrEmpty(c)).ToArray();
            // 후보 수만큼 칸을 나눈다(3칸 고정이면 후보가 2개일 때 한 칸이 비어 보임)
            float columns = Mathf.Max(1, choices.Length);
            for (int i = 0; i < choices.Length; i++)
            {
                string id = choices[i];
                // 카드의 위쪽 위치는 유지하고 아래쪽 여백만 줄여 한 줄 정도 확장합니다.
                // 따라서 상단 안내 문구는 가리지 않으면서 설명·이미지·버튼에 아래 공간을 제공합니다.
                var cell = UiKit.Rect(root, "Augment_" + id); UiKit.Anchor(cell, i / columns, 0, (i + 1) / columns, 1, 6, 90);
                cell.offsetMin = new Vector2(cell.offsetMin.x, 30);
                var panel = UiKit.Panel(cell, "Card", Palette.Card, rounded: true); UiKit.Stretch(panel.rectTransform);
                UiKit.AddFrame(panel, Palette.CardBorder);
                // 증강 이름은 규칙 카탈로그의 원래 표기를 그대로 사용합니다.
                // HIDDEN 손실 제어도 다른 증강 이름과 마찬가지로 한 줄로 표시합니다.
                var category = Label(panel.rectTransform, StockRules.Category(id), 8, 22, 13);
                category.alignment = TextAnchor.MiddleCenter; category.color = Palette.SubText;
                var name = UiKit.Label(panel.transform, StockRules.Name(id), 20, Palette.Accent, TextAnchor.UpperCenter, FontStyle.Bold);
                name.name = "AugmentName_" + id;
                UiKit.Stretch(name.rectTransform, 12, 34, 12, 0);
                name.rectTransform.anchorMin = new Vector2(0, 1); name.rectTransform.anchorMax = Vector2.one;
                name.rectTransform.offsetMin = new Vector2(12, -66); name.rectTransform.offsetMax = new Vector2(-12, -34);
                name.resizeTextForBestFit = true; name.resizeTextMinSize = 16; name.resizeTextMaxSize = 20;
                name.verticalOverflow = VerticalWrapMode.Truncate;
                // Clip/scroll long descriptions in their own region; artwork never covers the text.
                var viewport = UiKit.Rect(panel.transform, "AugmentDescriptionViewport_" + id);
                UiKit.Stretch(viewport, 16, 76, 16, 198);
                var content = UiKit.ScrollContent(viewport, "AugmentDescriptionContent_" + id);
                var layout = content.gameObject.AddComponent<VerticalLayoutGroup>();
                layout.childControlWidth = true; layout.childControlHeight = true;
                layout.childForceExpandHeight = false; layout.childForceExpandWidth = true;
                content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
                var description = UiKit.Label(content, StockRules.Description(id), 14, Palette.Text, TextAnchor.UpperLeft);
                description.name = "AugmentDescription_" + id;
                description.verticalOverflow = VerticalWrapMode.Truncate;
                var artwork = AugmentArtwork.Create(panel.transform, id, 90);
                UiKit.Place(artwork, new Vector2(.5f, 0), new Vector2(.5f, 0), new Vector2(0, 96), new Vector2(90, 90));
                var button = UiKit.Button(panel.transform, "이 증강 선택", 14, Palette.Accent, Color.white, () => controller.ChooseAugment(id, focus));
                button.name = "ChooseAugment_" + id;
                UiKit.Place((RectTransform)button.transform, new Vector2(.5f, 0), new Vector2(.5f, 0), new Vector2(0, 14), new Vector2(160, 36));
                bool pending = controller.Store.HasPending(StockRules.Choose) || controller.Store.HasPending(StockRules.Reroll);
                button.interactable = !State.paused && !pending;
                bool rerolled = Portfolio.candidateRerolled?.ElementAtOrDefault(i) == true;
                bool noneLeft = !rerolled && Portfolio.augmentRerollsExhausted; // 고른 증강이 빠져서 새로 나올 후보가 없음
                var reroll = UiKit.Button(panel.transform, rerolled ? "다시 뽑기 사용 완료" : noneLeft ? "남은 후보 없음" : "다시 뽑기 (1/1)", 13,
                    Palette.CardBorder, Palette.Text, () => controller.RerollAugment(id));
                reroll.name = "RerollAugment_" + id;
                UiKit.Place((RectTransform)reroll.transform, new Vector2(.5f, 0), new Vector2(.5f, 0), new Vector2(0, 56), new Vector2(160, 32));
                reroll.interactable = !rerolled && !noneLeft && !State.paused && !pending;
                // 증강 후보가 처음 뜰 때 카드가 한 장씩 뒤집히며 공개
                UiAnim.FlipIn(cell, "augment:" + State.turn + ":" + i + ":" + id, 0.05f + i * 0.1f, 0.28f);
            }
        }
        private static string FormatCompactProfit(long pnl)
        {
            if (pnl == 0) return "0원";
            string sign = pnl > 0 ? "+" : "-";
            long abs = Math.Abs(pnl);
            if (abs >= 100000000L) return sign + (abs / 100000000.0).ToString("0.#") + "억";
            if (abs >= 10000L) return sign + (abs / 10000L).ToString("N0") + "만";
            return sign + abs.ToString("N0") + "원";
        }
        private static Text Label(RectTransform parent, string text, float top, float height, int size = 14)
        {
            var t = UiKit.Label(parent, text, size, Palette.Text, TextAnchor.MiddleLeft);
            t.rectTransform.anchorMin = new Vector2(0, 1); t.rectTransform.anchorMax = Vector2.one;
            t.rectTransform.offsetMin = new Vector2(4, -top - height); t.rectTransform.offsetMax = new Vector2(-4, -top);
            return t;
        }
    }

    /// <summary>차트를 가리지 않고 카드 2행(보유자 줄) 우측 상단에서 톡 뜨는 미니 체결 칩.</summary>
    internal sealed class FloatingCardTagFx : MonoBehaviour
    {
        private RectTransform _rt;
        private CanvasGroup _cg;
        private Vector2 _startPos;
        private float _t;
        private const float LifeSeconds = 1.25f;

        public static void SpawnHeader(RectTransform parent, string text, Color accent)
        {
            if (parent == null) return;
            // 같은 카드에 기존 체결 칩이 남아 있으면 교체해서 겹침 방지
            var prev = parent.Find("FloatingCardTag");
            if (prev != null) UnityEngine.Object.Destroy(prev.gameObject);

            var box = UiKit.Panel(parent, "FloatingCardTag", accent, rounded: true);
            var rt = box.rectTransform;
            rt.anchorMin = rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(1f, 1f);
            Vector2 start = new Vector2(-8f, -30f); // 2행(보유자 줄) 우측 끝 — 차트(top 53px) 위쪽이라 0px 침범
            rt.anchoredPosition = start;
            var inner = UiKit.Panel(rt, "Inner", new Color32(0x18, 0x11, 0x0B, 0xF2), rounded: true);
            UiKit.Stretch(inner.rectTransform, 1.5f, 1.5f, 1.5f, 1.5f);
            var label = UiKit.Label(inner.transform, text, 10, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            UiKit.Stretch(label.rectTransform, 6, 1, 6, 1);
            float w = Mathf.Clamp(label.preferredWidth + 16f, 54f, 150f);
            rt.sizeDelta = new Vector2(w, 18f);
            rt.SetAsLastSibling();

            var fx = box.gameObject.AddComponent<FloatingCardTagFx>();
            fx._rt = rt;
            fx._startPos = start;
            fx._cg = box.gameObject.AddComponent<CanvasGroup>();
            fx._cg.blocksRaycasts = false;
        }

        private void Update()
        {
            _t += Time.unscaledDeltaTime;
            float p = Mathf.Clamp01(_t / LifeSeconds);
            // 차트 반대쪽(위)으로 살짝 8px만 떠오르며 페이드아웃
            _rt.anchoredPosition = _startPos + new Vector2(0f, Mathf.Lerp(0f, 8f, p));
            if (_t < 0.10f) _rt.localScale = Vector3.one * Mathf.Lerp(0.8f, 1.08f, _t / 0.10f);
            else if (_t < 0.18f) _rt.localScale = Vector3.one * Mathf.Lerp(1.08f, 1f, (_t - 0.10f) / 0.08f);
            else _rt.localScale = Vector3.one;
            _cg.alpha = p > 0.65f ? Mathf.Clamp01((1f - p) / 0.35f) : 1f;
            if (_t >= LifeSeconds) Destroy(gameObject);
        }
    }
}
