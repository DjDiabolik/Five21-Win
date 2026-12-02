using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Media;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

namespace Five21;

public partial class Form1 : Form
{
    private const int ColumnCount = 5;
    private const int InitialLives = 10;
    private const int HeaderHeight = 62;

    private enum ScreenMode
    {
        MainMenu,
        Shuffling,
        Playing
    }

    private enum Suit
    {
        Hearts,
        Diamonds,
        Clubs,
        Spades
    }

    private enum RoundState
    {
        WaitingToDraw,
        WaitingToPlace,
        RoundEnded
    }

    private sealed class Card
    {
        public Suit Suit { get; }
        public int Rank { get; }

        public Card(Suit suit, int rank)
        {
            Suit = suit;
            Rank = rank;
        }

        public int BaseValue => Rank == 1 ? 1 : (Rank >= 10 ? 10 : Rank);

        public string RankLabel => Rank switch
        {
            1 => "A",
            11 => "J",
            12 => "Q",
            13 => "K",
            _ => Rank.ToString()
        };

        public string SuitSymbol => Suit switch
        {
            Suit.Hearts => "♥",
            Suit.Diamonds => "♦",
            Suit.Clubs => "♣",
            Suit.Spades => "♠",
            _ => "?"
        };

        public bool IsRed => Suit == Suit.Hearts || Suit == Suit.Diamonds;

        public string DisplayName => $"{RankLabel}{SuitSymbol}";
    }

    private static readonly Card[] MenuShowcaseCards =
    {
        new(Suit.Spades, 1),
        new(Suit.Hearts, 13),
        new(Suit.Clubs, 12),
        new(Suit.Diamonds, 11),
        new(Suit.Hearts, 10)
    };

    private readonly List<Card> deck = new();
    private readonly List<Card>[] columns = new List<Card>[ColumnCount];
    private readonly Button btnStartGame = new();
    private readonly Button btnExitGame = new();
    private readonly Button btnNextRound = new();
    private readonly System.Windows.Forms.Timer shuffleTimer = new();

    private ScreenMode screenMode = ScreenMode.MainMenu;
    private Card? currentCard;
    private RoundState state;
    private int lives = InitialLives;
    private int hoveredColumn = -1;
    private string statusMessage = string.Empty;
    private string endSummary = string.Empty;
    private bool isSessionGameOver;

    private int shuffleDurationMs;
    private int shuffleElapsedMs;
    private long shuffleStartTicks;
    private SoundPlayer? shuffleSoundPlayer;
    private MemoryStream? shuffleSoundStream;

    private bool isDragging;
    private bool mouseDownOnDeck;
    private Point dragStartPoint;
    private Point dragOffset;
    private Point dragCardLocation;

    private static string GetAppVersionLabel()
    {
        Version? v = Assembly.GetExecutingAssembly().GetName().Version;
        if (v == null)
        {
            return "v1.0";
        }

        return v.Build > 0
            ? $"v{v.Major}.{v.Minor}.{v.Build}"
            : $"v{v.Major}.{v.Minor}";
    }

    public Form1()
    {
        InitializeComponent();

        for (int i = 0; i < ColumnCount; i++)
        {
            columns[i] = new List<Card>();
        }

        Text = $"Five21 - Cinque21 {GetAppVersionLabel()}";
        string? exePath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
        {
            Icon = Icon.ExtractAssociatedIcon(exePath) ?? Icon;
        }
        ClientSize = new Size(980, 640);
        MinimumSize = new Size(880, 560);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(18, 92, 48);
        DoubleBuffered = true;
        ResizeRedraw = true;
        KeyPreview = true;

        ConfigureMenuButton(btnStartGame, "Inizia", Color.FromArgb(240, 195, 65), Color.FromArgb(25, 25, 25));
        btnStartGame.Click += (_, _) => StartNewSession();
        Controls.Add(btnStartGame);

        ConfigureMenuButton(btnExitGame, "Esci", Color.FromArgb(185, 58, 58), Color.White);
        btnExitGame.Click += (_, _) => Close();
        Controls.Add(btnExitGame);

        btnNextRound.Size = new Size(230, 36);
        btnNextRound.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
        btnNextRound.BackColor = Color.FromArgb(240, 195, 65);
        btnNextRound.ForeColor = Color.FromArgb(25, 25, 25);
        btnNextRound.FlatStyle = FlatStyle.Flat;
        btnNextRound.FlatAppearance.BorderSize = 0;
        btnNextRound.Cursor = Cursors.Hand;
        btnNextRound.Click += (_, _) => OnNextRoundClicked();
        Controls.Add(btnNextRound);

        shuffleTimer.Interval = 33;
        shuffleTimer.Tick += ShuffleTimer_Tick;

        MouseDown += Form1_MouseDown;
        MouseMove += Form1_MouseMove;
        MouseUp += Form1_MouseUp;
        KeyDown += Form1_KeyDown;
        Deactivate += (_, _) => CancelPointerInteraction();
        Resize += (_, _) => PositionControls();
        FormClosed += (_, _) => CleanupShuffleResources();

        ShowMainMenu();
    }

    private static void ConfigureMenuButton(Button button, string text, Color backColor, Color foreColor)
    {
        button.Text = text;
        button.Size = new Size(220, 42);
        button.Font = new Font("Segoe UI", 11.5f, FontStyle.Bold);
        button.BackColor = backColor;
        button.ForeColor = foreColor;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.Cursor = Cursors.Hand;
    }

    private void ShowMainMenu()
    {
        StopShuffleTransition();
        screenMode = ScreenMode.MainMenu;
        UpdateControls();
        Invalidate();
    }

    private void StartNewSession()
    {
        lives = InitialLives;
        isSessionGameOver = false;
        BeginShuffleTransition();
    }

    private void BeginShuffleTransition()
    {
        CancelPointerInteraction();
        StopShuffleTransition();

        screenMode = ScreenMode.Shuffling;
        hoveredColumn = -1;
        Cursor = Cursors.Default;

        shuffleDurationMs = RandomNumberGenerator.GetInt32(3000, 5001);
        shuffleElapsedMs = 0;
        shuffleStartTicks = Environment.TickCount64;

        UpdateControls();
        StartShuffleAudio(shuffleDurationMs);
        shuffleTimer.Start();
        Invalidate();
    }

    private void ShuffleTimer_Tick(object? sender, EventArgs e)
    {
        shuffleElapsedMs = (int)(Environment.TickCount64 - shuffleStartTicks);
        if (shuffleElapsedMs >= shuffleDurationMs)
        {
            StopShuffleTransition();
            StartNewRound();
            return;
        }

        Invalidate();
    }

    private void StopShuffleTransition()
    {
        shuffleTimer.Stop();
        StopShuffleAudio();
    }

    private void StartShuffleAudio(int durationMs)
    {
        StopShuffleAudio();
        try
        {
            shuffleSoundStream = BuildShuffleWavStream(durationMs);
            shuffleSoundPlayer = new SoundPlayer(shuffleSoundStream);
            shuffleSoundPlayer.Play();
        }
        catch
        {
            StopShuffleAudio();
        }
    }

    private void StopShuffleAudio()
    {
        if (shuffleSoundPlayer != null)
        {
            try
            {
                shuffleSoundPlayer.Stop();
            }
            catch
            {
            }
            shuffleSoundPlayer.Dispose();
            shuffleSoundPlayer = null;
        }

        if (shuffleSoundStream != null)
        {
            shuffleSoundStream.Dispose();
            shuffleSoundStream = null;
        }
    }

    private void CleanupShuffleResources()
    {
        StopShuffleTransition();
        shuffleTimer.Dispose();
    }

    private static MemoryStream BuildShuffleWavStream(int durationMs)
    {
        const int sampleRate = 22050;
        int totalSamples = (int)((long)sampleRate * durationMs / 1000);
        short[] samples = new short[totalSamples];

        Random rng = new(RandomNumberGenerator.GetInt32(int.MaxValue));
        int cursor = (int)(sampleRate * 0.08);
        int endMargin = Math.Max(cursor, totalSamples - (int)(sampleRate * 0.14));

        // Raffiche di "riffle" ripetute fino al termine della durata richiesta
        while (cursor < endMargin)
        {
            int burstCards = rng.Next(14, 22);
            for (int cardIdx = 0; cardIdx < burstCards && cursor < endMargin; cardIdx++)
            {
                int flickSamples = (int)(sampleRate * (0.011 + rng.NextDouble() * 0.008));
                int stepSamples = (int)(sampleRate * (0.018 + rng.NextDouble() * 0.012));
                float prevRaw = 0f;
                float lowState = 0f;

                for (int i = 0; i < flickSamples && cursor + i < totalSamples; i++)
                {
                    float t = (float)i / flickSamples;
                    float env = MathF.Exp(-t * 6.5f) * (1f - MathF.Exp(-t * 45f));
                    float white = (float)(rng.NextDouble() * 2.0 - 1.0);
                    float crisp = white - prevRaw * 0.62f;
                    prevRaw = white;

                    lowState = lowState * 0.72f + white * 0.28f;
                    float cardBody = MathF.Sin(2f * MathF.PI * 260f * i / sampleRate) * MathF.Exp(-t * 14f) * 0.35f;
                    float mixed = (crisp * 0.72f + lowState * 0.35f + cardBody) * env * 0.55f;

                    float existing = samples[cursor + i] / 32767f;
                    float sum = Math.Clamp(existing + mixed, -0.95f, 0.95f);
                    samples[cursor + i] = (short)(sum * 32767f);
                }

                cursor += stepSamples;
            }

            // Breve pausa tra una passata di mescolamento e la successiva
            cursor += (int)(sampleRate * (0.14 + rng.NextDouble() * 0.16));
        }

        // Colpetto finale di chiusura del mazzo
        int tapStart = Math.Max(0, totalSamples - (int)(sampleRate * 0.11));
        int tapLen = Math.Min(totalSamples - tapStart, (int)(sampleRate * 0.045));
        float prevTap = 0f;
        for (int i = 0; i < tapLen; i++)
        {
            float t = (float)i / Math.Max(1, tapLen);
            float env = MathF.Exp(-t * 9f);
            float white = (float)(rng.NextDouble() * 2.0 - 1.0);
            float hp = white - prevTap * 0.5f;
            prevTap = white;
            float thud = MathF.Sin(2f * MathF.PI * 165f * i / sampleRate) * MathF.Exp(-t * 12f) * 0.45f;
            float val = Math.Clamp((hp * 0.45f + thud) * env * 0.6f, -0.95f, 0.95f);
            samples[tapStart + i] = (short)(val * 32767f);
        }

        int dataBytes = totalSamples * 2;
        MemoryStream ms = new(44 + dataBytes);
        using (BinaryWriter writer = new(ms, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + dataBytes);
            writer.Write(Encoding.ASCII.GetBytes("WAVE"));
            writer.Write(Encoding.ASCII.GetBytes("fmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(sampleRate);
            writer.Write(sampleRate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(dataBytes);

            for (int i = 0; i < totalSamples; i++)
            {
                writer.Write(samples[i]);
            }
        }

        ms.Position = 0;
        return ms;
    }

    private void StartNewRound()
    {
        if (lives <= 0)
        {
            screenMode = ScreenMode.Playing;
            isSessionGameOver = true;
            state = RoundState.RoundEnded;
            UpdateControls();
            Invalidate();
            return;
        }

        screenMode = ScreenMode.Playing;
        isSessionGameOver = false;

        BuildAndShuffleDeck();
        for (int i = 0; i < ColumnCount; i++)
        {
            columns[i].Clear();
        }

        currentCard = null;
        hoveredColumn = -1;
        CancelPointerInteraction();
        endSummary = string.Empty;
        state = RoundState.WaitingToDraw;
        statusMessage = "Clicca sul mazzo in alto a destra (o premi Spazio) per girare una carta.";

        UpdateControls();
        Invalidate();
    }

    private void CancelPointerInteraction()
    {
        if (isDragging || mouseDownOnDeck)
        {
            isDragging = false;
            mouseDownOnDeck = false;
            Capture = false;
            Invalidate();
        }
    }

    private void BuildAndShuffleDeck()
    {
        deck.Clear();
        foreach (Suit suit in Enum.GetValues<Suit>())
        {
            for (int rank = 1; rank <= 13; rank++)
            {
                deck.Add(new Card(suit, rank));
            }
        }

        for (int pass = 0; pass < 5; pass++)
        {
            for (int i = deck.Count - 1; i > 0; i--)
            {
                int j = RandomNumberGenerator.GetInt32(i + 1);
                (deck[i], deck[j]) = (deck[j], deck[i]);
            }
        }
    }

    private static int CalculateColumnTotal(IReadOnlyList<Card> cards, Card? extraCard = null)
    {
        int sum = 0;
        int aces = 0;

        for (int i = 0; i < cards.Count; i++)
        {
            if (cards[i].Rank == 1) aces++;
            sum += cards[i].BaseValue;
        }

        if (extraCard != null)
        {
            if (extraCard.Rank == 1) aces++;
            sum += extraCard.BaseValue;
        }

        while (aces > 0 && sum + 10 <= 21)
        {
            sum += 10;
            aces--;
        }

        return sum;
    }

    private int CalculateAllColumnsTotal()
    {
        int total = 0;
        for (int i = 0; i < ColumnCount; i++)
        {
            total += CalculateColumnTotal(columns[i]);
        }
        return total;
    }

    private void DrawCardFromDeck()
    {
        if (state != RoundState.WaitingToDraw)
        {
            return;
        }

        if (deck.Count == 0)
        {
            EndRound("Mazzo esaurito!");
            return;
        }

        int lastIndex = deck.Count - 1;
        currentCard = deck[lastIndex];
        deck.RemoveAt(lastIndex);

        bool canPlaceAnywhere = false;
        for (int i = 0; i < ColumnCount; i++)
        {
            if (CalculateColumnTotal(columns[i], currentCard) <= 21)
            {
                canPlaceAnywhere = true;
                break;
            }
        }

        if (!canPlaceAnywhere)
        {
            EndRound($"Pescato {currentCard.DisplayName}: sballo inevitabile in tutte le 5 colonne!");
            return;
        }

        state = RoundState.WaitingToPlace;
        statusMessage = $"Carta pescata: {currentCard.DisplayName}. Trascinala o clicca su una colonna (o premi 1-5).";
        Invalidate();
    }

    private void PlaceCardOnColumn(int columnIndex)
    {
        if (state != RoundState.WaitingToPlace || currentCard == null)
        {
            return;
        }

        if (columnIndex < 0 || columnIndex >= ColumnCount)
        {
            return;
        }

        isDragging = false;
        Capture = false;

        int newTotal = CalculateColumnTotal(columns[columnIndex], currentCard);
        if (newTotal > 21)
        {
            Card wrongCard = currentCard;
            EndRound($"Sballo sulla Colonna {columnIndex + 1} con {wrongCard.DisplayName} ({newTotal} > 21). Carta errata esclusa dal conteggio.");
            return;
        }

        columns[columnIndex].Add(currentCard);
        currentCard = null;

        int grandTotal = CalculateAllColumnsTotal();
        if (grandTotal == 105)
        {
            EndRound("CINQUE 21! Hai completato tutte le 5 colonne a 21!");
            return;
        }

        if (deck.Count == 0)
        {
            EndRound("Mazzo esaurito!");
            return;
        }

        state = RoundState.WaitingToDraw;
        hoveredColumn = -1;
        statusMessage = "Clicca sul mazzo in alto a destra (o premi Spazio) per girare la prossima carta.";
        Invalidate();
    }

    private void EndRound(string reason)
    {
        int total = CalculateAllColumnsTotal();
        int bonusLives = total switch
        {
            105 => 5,
            104 => 4,
            103 => 3,
            102 => 2,
            101 => 1,
            _ => 0
        };

        if (bonusLives > 0)
        {
            lives += bonusLives;
        }
        else
        {
            lives = Math.Max(0, lives - 1);
        }

        state = RoundState.RoundEnded;
        hoveredColumn = -1;
        isDragging = false;
        mouseDownOnDeck = false;
        Capture = false;
        isSessionGameOver = lives <= 0;

        string rewardText = bonusLives > 0
            ? $"Premio: +{bonusLives} {(bonusLives == 1 ? "vita" : "vite")}!"
            : "Persa 1 vita (serve almeno 101).";

        statusMessage = reason;
        endSummary = isSessionGameOver
            ? $"Totale finale: {total} / 105  |  {rewardText}  |  VITE ESAURITE: GAME OVER!"
            : $"Totale finale: {total} / 105  |  {rewardText}  |  Vite rimanenti: {lives}";

        UpdateControls();
        Invalidate();
    }

    private void OnNextRoundClicked()
    {
        if (isSessionGameOver)
        {
            StartNewSession();
        }
        else
        {
            StartNewRound();
        }
    }

    private void UpdateControls()
    {
        bool isMenu = screenMode == ScreenMode.MainMenu;
        btnStartGame.Visible = isMenu;
        btnExitGame.Visible = isMenu;

        if (screenMode == ScreenMode.Playing && state == RoundState.RoundEnded)
        {
            btnNextRound.Text = isSessionGameOver
                ? "Nuova Sessione (10 Vite)"
                : "Prossima Partita";
            btnNextRound.Visible = true;
        }
        else
        {
            btnNextRound.Visible = false;
        }

        PositionControls();
    }

    private void PositionControls()
    {
        int centerBtnX = Math.Max(20, (ClientSize.Width - btnStartGame.Width) / 2);
        btnStartGame.Location = new Point(centerBtnX, ClientSize.Height - 165);
        btnExitGame.Location = new Point(centerBtnX, ClientSize.Height - 110);

        btnNextRound.Location = new Point(
            Math.Max(20, (ClientSize.Width - btnNextRound.Width) / 2),
            ClientSize.Height - 46
        );
    }

    private Rectangle GetDeckRect()
    {
        int cardW = 94;
        int cardH = 132;
        int x = ClientSize.Width - cardW - 28;
        int y = HeaderHeight + 16;
        return new Rectangle(x, y, cardW, cardH);
    }

    private Rectangle GetDrawnCardRect()
    {
        Rectangle deckRect = GetDeckRect();
        return new Rectangle(deckRect.Left - deckRect.Width - 20, deckRect.Top, deckRect.Width, deckRect.Height);
    }

    private Rectangle GetColumnRect(int index)
    {
        int marginX = 28;
        int gap = 18;
        int top = HeaderHeight + 196;
        int bottomMargin = 80;
        int availableW = ClientSize.Width - (marginX * 2) - (gap * (ColumnCount - 1));
        int colW = Math.Max(120, availableW / ColumnCount);
        int totalRowW = (colW * ColumnCount) + (gap * (ColumnCount - 1));
        int startX = (ClientSize.Width - totalRowW) / 2;
        int colH = Math.Max(200, ClientSize.Height - top - bottomMargin);

        return new Rectangle(startX + index * (colW + gap), top, colW, colH);
    }

    private int FindColumnAtPoint(Point pointer, Rectangle? draggedRect = null)
    {
        for (int i = 0; i < ColumnCount; i++)
        {
            if (GetColumnRect(i).Contains(pointer))
            {
                return i;
            }
        }

        if (draggedRect.HasValue)
        {
            Rectangle r = draggedRect.Value;
            Point center = new(r.X + r.Width / 2, r.Y + r.Height / 2);
            for (int i = 0; i < ColumnCount; i++)
            {
                if (GetColumnRect(i).Contains(center))
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private void Form1_MouseDown(object? sender, MouseEventArgs e)
    {
        if (screenMode != ScreenMode.Playing || e.Button != MouseButtons.Left)
        {
            return;
        }

        if (state == RoundState.WaitingToDraw)
        {
            if (GetDeckRect().Contains(e.Location))
            {
                mouseDownOnDeck = true;
            }
            return;
        }

        if (state == RoundState.WaitingToPlace && currentCard != null)
        {
            Rectangle drawnRect = GetDrawnCardRect();
            if (drawnRect.Contains(e.Location))
            {
                isDragging = true;
                dragStartPoint = e.Location;
                dragOffset = new Point(e.X - drawnRect.X, e.Y - drawnRect.Y);
                dragCardLocation = drawnRect.Location;
                Capture = true;
                Invalidate();
                return;
            }

            int col = FindColumnAtPoint(e.Location);
            if (col >= 0)
            {
                PlaceCardOnColumn(col);
            }
        }
    }

    private void Form1_MouseMove(object? sender, MouseEventArgs e)
    {
        if (screenMode != ScreenMode.Playing)
        {
            Cursor = Cursors.Default;
            return;
        }

        if (isDragging && state == RoundState.WaitingToPlace && currentCard != null)
        {
            dragCardLocation = new Point(e.X - dragOffset.X, e.Y - dragOffset.Y);
            Rectangle draggedRect = new(dragCardLocation, GetDrawnCardRect().Size);
            hoveredColumn = FindColumnAtPoint(e.Location, draggedRect);
            Cursor = Cursors.Hand;
            Invalidate();
            return;
        }

        int newHover = -1;
        if (state == RoundState.WaitingToPlace)
        {
            newHover = FindColumnAtPoint(e.Location);
        }

        if (newHover != hoveredColumn)
        {
            hoveredColumn = newHover;
            Invalidate();
        }

        bool overDeck = state == RoundState.WaitingToDraw && GetDeckRect().Contains(e.Location);
        bool overDrawn = state == RoundState.WaitingToPlace && currentCard != null && GetDrawnCardRect().Contains(e.Location);
        Cursor = (overDeck || overDrawn || hoveredColumn >= 0) ? Cursors.Hand : Cursors.Default;
    }

    private void Form1_MouseUp(object? sender, MouseEventArgs e)
    {
        if (screenMode != ScreenMode.Playing || e.Button != MouseButtons.Left)
        {
            return;
        }

        if (mouseDownOnDeck)
        {
            mouseDownOnDeck = false;
            if (state == RoundState.WaitingToDraw && GetDeckRect().Contains(e.Location))
            {
                DrawCardFromDeck();
            }
            return;
        }

        if (isDragging)
        {
            isDragging = false;
            Capture = false;

            if (state == RoundState.WaitingToPlace && currentCard != null)
            {
                bool movedEnough = Math.Abs(e.X - dragStartPoint.X) > 5 || Math.Abs(e.Y - dragStartPoint.Y) > 5;
                if (movedEnough)
                {
                    Rectangle draggedRect = new(dragCardLocation, GetDrawnCardRect().Size);
                    int targetCol = FindColumnAtPoint(e.Location, draggedRect);
                    if (targetCol >= 0)
                    {
                        PlaceCardOnColumn(targetCol);
                        return;
                    }
                }
            }

            hoveredColumn = -1;
            Invalidate();
        }
    }

    private void Form1_KeyDown(object? sender, KeyEventArgs e)
    {
        if (screenMode != ScreenMode.Playing)
        {
            return;
        }

        if (state == RoundState.WaitingToDraw && e.KeyCode == Keys.Space)
        {
            DrawCardFromDeck();
            e.Handled = true;
            return;
        }

        if (state == RoundState.WaitingToPlace)
        {
            int col = e.KeyCode switch
            {
                Keys.D1 or Keys.NumPad1 => 0,
                Keys.D2 or Keys.NumPad2 => 1,
                Keys.D3 or Keys.NumPad3 => 2,
                Keys.D4 or Keys.NumPad4 => 3,
                Keys.D5 or Keys.NumPad5 => 4,
                _ => -1
            };

            if (col >= 0)
            {
                PlaceCardOnColumn(col);
                e.Handled = true;
                return;
            }
        }

        if (state == RoundState.RoundEnded && e.KeyCode == Keys.Enter)
        {
            OnNextRoundClicked();
            e.Handled = true;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        if (screenMode == ScreenMode.MainMenu)
        {
            DrawMainMenu(g);
            return;
        }

        if (screenMode == ScreenMode.Shuffling)
        {
            DrawShufflingScreen(g);
            return;
        }

        DrawHeader(g);
        DrawDeckAndDrawnCard(g);
        DrawColumns(g);
        DrawFooterMessage(g);

        if (isDragging && currentCard != null)
        {
            Rectangle draggedRect = new(dragCardLocation, GetDrawnCardRect().Size);
            DrawCardShadow(g, draggedRect, 6, 8);
            DrawCardFace(g, currentCard, draggedRect);
        }
    }

    private void DrawMainMenu(Graphics g)
    {
        using Pen tableBorder = new(Color.FromArgb(55, 145, 88), 2);
        using GraphicsPath borderPath = CreateRoundedRect(new Rectangle(18, 18, ClientSize.Width - 36, ClientSize.Height - 36), 16);
        g.DrawPath(tableBorder, borderPath);

        using Font titleFont = new("Segoe UI", 42f, FontStyle.Bold);
        using Font subtitleFont = new("Segoe UI", 13f, FontStyle.Bold);
        using Font rulesFont = new("Segoe UI", 10.5f, FontStyle.Regular);
        using SolidBrush goldBrush = new(Color.FromArgb(245, 205, 75));
        using SolidBrush whiteBrush = new(Color.FromArgb(235, 245, 238));

        DrawCenteredText(g, "FIVE21", titleFont, goldBrush, new Rectangle(24, 38, ClientSize.Width - 48, 66));
        DrawCenteredText(g, $"Cinque21 - Solitario {GetAppVersionLabel()}", subtitleFont, whiteBrush, new Rectangle(24, 102, ClientSize.Width - 48, 28));

        int centerX = ClientSize.Width / 2;
        int fanCenterY = 228;
        int cardW = 92;
        int cardH = 128;

        for (int i = 0; i < MenuShowcaseCards.Length; i++)
        {
            float offsetIndex = i - 2f;
            float angle = offsetIndex * 9f;
            float dx = offsetIndex * 46f;
            float dy = MathF.Abs(offsetIndex) * 7f;

            GraphicsState saved = g.Save();
            g.TranslateTransform(centerX + dx, fanCenterY + dy);
            g.RotateTransform(angle);
            Rectangle cardRect = new(-cardW / 2, -cardH / 2, cardW, cardH);
            DrawCardShadow(g, cardRect, 3, 5);
            DrawCardFace(g, MenuShowcaseCards[i], cardRect);
            g.Restore(saved);
        }

        DrawCenteredText(
            g,
            "Completa le 5 colonne avvicinandoti il più possibile a 21 senza sballare. Hai 10 vite per sessione!",
            rulesFont,
            whiteBrush,
            new Rectangle(40, ClientSize.Height - 220, ClientSize.Width - 80, 36)
        );
    }

    private void DrawShufflingScreen(Graphics g)
    {
        float progress = Math.Clamp((float)shuffleElapsedMs / Math.Max(1, shuffleDurationMs), 0f, 1f);
        float phase = shuffleElapsedMs / 1000f;

        int centerX = ClientSize.Width / 2;
        int centerY = ClientSize.Height / 2 - 42;
        int cardW = 94;
        int cardH = 132;

        float split = MathF.Abs(MathF.Sin(phase * 4.8f)) * 78f;
        float tilt = MathF.Sin(phase * 4.8f) * 8f;

        // Mazzo sinistro
        GraphicsState savedLeft = g.Save();
        g.TranslateTransform(centerX - split, centerY);
        g.RotateTransform(-tilt);
        Rectangle leftRect = new(-cardW / 2, -cardH / 2, cardW, cardH);
        DrawCardShadow(g, leftRect, 4, 6);
        DrawCardBack(g, leftRect, 0, true, false);
        g.Restore(savedLeft);

        // Mazzo destro
        GraphicsState savedRight = g.Save();
        g.TranslateTransform(centerX + split, centerY);
        g.RotateTransform(tilt);
        Rectangle rightRect = new(-cardW / 2, -cardH / 2, cardW, cardH);
        DrawCardShadow(g, rightRect, 4, 6);
        DrawCardBack(g, rightRect, 0, true, false);
        g.Restore(savedRight);

        // Carta centrale in movimento durante l'incrocio
        float flyX = MathF.Sin(phase * 15f) * (split * 0.65f);
        float flyY = -MathF.Abs(MathF.Cos(phase * 15f)) * 18f;
        Rectangle flyRect = new((int)(centerX + flyX - cardW / 2f), (int)(centerY + flyY - cardH / 2f), cardW, cardH);
        DrawCardShadow(g, flyRect, 3, 5);
        DrawCardBack(g, flyRect, 0, false, false);

        int dots = (shuffleElapsedMs / 350) % 4;
        string shuffleText = "Mischio le carte" + new string('.', dots);

        using Font msgFont = new("Segoe UI", 18f, FontStyle.Bold);
        using SolidBrush goldBrush = new(Color.FromArgb(245, 205, 75));
        DrawCenteredText(g, shuffleText, msgFont, goldBrush, new Rectangle(24, centerY + 95, ClientSize.Width - 48, 36));

        int barW = 280;
        int barH = 10;
        Rectangle barBg = new(centerX - barW / 2, centerY + 142, barW, barH);
        Rectangle barFill = new(barBg.X, barBg.Y, Math.Max(10, (int)(barW * progress)), barH);

        using GraphicsPath bgPath = CreateRoundedRect(barBg, 5);
        using GraphicsPath fillPath = CreateRoundedRect(barFill, 5);
        using SolidBrush bgBrush = new(Color.FromArgb(12, 64, 34));
        using SolidBrush fillBrush = new(Color.FromArgb(245, 205, 75));
        g.FillPath(bgBrush, bgPath);
        g.FillPath(fillBrush, fillPath);
    }

    private void DrawHeader(Graphics g)
    {
        using SolidBrush headerBrush = new(Color.FromArgb(12, 64, 34));
        g.FillRectangle(headerBrush, 0, 0, ClientSize.Width, HeaderHeight);

        using Pen borderPen = new(Color.FromArgb(40, 120, 70), 2);
        g.DrawLine(borderPen, 0, HeaderHeight, ClientSize.Width, HeaderHeight);

        using Font titleFont = new("Segoe UI", 16f, FontStyle.Bold);
        using Font infoFont = new("Segoe UI", 11.5f, FontStyle.Bold);
        using SolidBrush textBrush = new(Color.White);
        using SolidBrush goldBrush = new(Color.FromArgb(245, 205, 75));

        g.DrawString("FIVE21", titleFont, goldBrush, 24, 15);

        int currentTotal = CalculateAllColumnsTotal();
        string stats = $"Vite: {lives}    |    Totale colonne: {currentTotal} / 105    |    Carte nel mazzo: {deck.Count}";
        SizeF statsSize = g.MeasureString(stats, infoFont);
        g.DrawString(stats, infoFont, textBrush, ClientSize.Width - statsSize.Width - 28, 20);
    }

    private void DrawDeckAndDrawnCard(Graphics g)
    {
        Rectangle deckRect = GetDeckRect();
        Rectangle drawnRect = GetDrawnCardRect();

        using Font labelFont = new("Segoe UI", 9f, FontStyle.Bold);
        using SolidBrush labelBrush = new(Color.FromArgb(220, 240, 225));

        Rectangle infoArea = new(28, deckRect.Top + 12, drawnRect.Left - 52, deckRect.Height - 12);
        using Font statusFont = new("Segoe UI", 11f, FontStyle.Regular);
        g.DrawString(statusMessage, statusFont, labelBrush, infoArea);

        if (currentCard != null && !isDragging)
        {
            DrawCardShadow(g, drawnRect, 3, 4);
            DrawCardFace(g, currentCard, drawnRect);
        }
        else
        {
            using Pen slotPen = new(Color.FromArgb(90, 165, 115), 2) { DashStyle = DashStyle.Dash };
            using GraphicsPath slotPath = CreateRoundedRect(drawnRect, 8);
            g.DrawPath(slotPen, slotPath);
            if (!isDragging)
            {
                DrawCenteredText(g, "VUOTO", labelFont, labelBrush, drawnRect);
            }
        }

        DrawCenteredText(
            g,
            "CARTA PESCATA",
            labelFont,
            labelBrush,
            new Rectangle(drawnRect.X - 18, drawnRect.Bottom + 5, drawnRect.Width + 36, 18)
        );

        if (deck.Count > 0)
        {
            DrawCardShadow(g, deckRect, 3, 4);
            DrawCardBack(g, deckRect, deck.Count, state == RoundState.WaitingToDraw);
        }
        else
        {
            using Pen emptyDeckPen = new(Color.FromArgb(90, 165, 115), 2) { DashStyle = DashStyle.Dash };
            using GraphicsPath emptyPath = CreateRoundedRect(deckRect, 8);
            g.DrawPath(emptyDeckPen, emptyPath);
            DrawCenteredText(g, "0 CARTE", labelFont, labelBrush, deckRect);
        }

        DrawCenteredText(
            g,
            "MAZZO",
            labelFont,
            labelBrush,
            new Rectangle(deckRect.X - 10, deckRect.Bottom + 5, deckRect.Width + 20, 18)
        );
    }

    private void DrawColumns(Graphics g)
    {
        using Font headerFont = new("Segoe UI", 10f, FontStyle.Bold);
        using Font totalFont = new("Segoe UI", 11f, FontStyle.Bold);
        using SolidBrush whiteBrush = new(Color.White);
        using SolidBrush twentyOneBrush = new(Color.FromArgb(120, 255, 150));

        for (int i = 0; i < ColumnCount; i++)
        {
            Rectangle colRect = GetColumnRect(i);
            bool isHovered = i == hoveredColumn;

            using SolidBrush colBg = new(isHovered
                ? Color.FromArgb(34, 130, 72)
                : Color.FromArgb(24, 108, 58));
            using Pen colBorder = new(isHovered
                ? Color.FromArgb(245, 205, 75)
                : Color.FromArgb(70, 150, 100), isHovered ? 2.5f : 1.5f);

            using GraphicsPath colPath = CreateRoundedRect(colRect, 10);
            g.FillPath(colBg, colPath);
            g.DrawPath(colBorder, colPath);

            int colTotal = CalculateColumnTotal(columns[i]);
            DrawCenteredText(g, $"Colonna {i + 1}", headerFont, whiteBrush, new Rectangle(colRect.X, colRect.Y - 24, colRect.Width, 20));

            int cardW = Math.Min(96, colRect.Width - 16);
            int cardH = 132;
            int cardX = colRect.X + (colRect.Width - cardW) / 2;
            int cardsTop = colRect.Y + 10;

            List<Card> colCards = columns[i];
            int maxStackHeight = Math.Max(40, colRect.Height - cardH - 46);
            int stepY = colCards.Count > 1
                ? Math.Min(32, Math.Max(22, maxStackHeight / (colCards.Count - 1)))
                : 0;

            for (int c = 0; c < colCards.Count; c++)
            {
                Rectangle cardRect = new(cardX, cardsTop + c * stepY, cardW, cardH);
                DrawCardShadow(g, cardRect, 2, 3);
                DrawCardFace(g, colCards[c], cardRect);
            }

            Rectangle totalRect = new(colRect.X, colRect.Bottom - 30, colRect.Width, 24);
            DrawCenteredText(g, $"{colTotal} / 21", totalFont, colTotal == 21 ? twentyOneBrush : whiteBrush, totalRect);
        }
    }

    private void DrawFooterMessage(Graphics g)
    {
        if (state != RoundState.RoundEnded || string.IsNullOrEmpty(endSummary))
        {
            return;
        }

        using Font summaryFont = new("Segoe UI", 11f, FontStyle.Bold);
        using SolidBrush summaryBrush = new(isSessionGameOver
            ? Color.FromArgb(255, 130, 130)
            : Color.FromArgb(255, 225, 120));

        Rectangle rect = new(24, ClientSize.Height - 76, ClientSize.Width - 48, 26);
        DrawCenteredText(g, endSummary, summaryFont, summaryBrush, rect);
    }

    private static void DrawCardShadow(Graphics g, Rectangle rect, int offsetX, int offsetY)
    {
        Rectangle shadowRect = new(rect.X + offsetX, rect.Y + offsetY, rect.Width, rect.Height);
        using GraphicsPath shadowPath = CreateRoundedRect(shadowRect, 8);
        using SolidBrush shadowBrush = new(Color.FromArgb(75, 0, 0, 0));
        g.FillPath(shadowBrush, shadowPath);
    }

    private static void DrawCardFace(Graphics g, Card card, Rectangle rect)
    {
        using GraphicsPath path = CreateRoundedRect(rect, 8);
        using SolidBrush bgBrush = new(Color.FromArgb(252, 251, 247));
        using Pen borderPen = new(Color.FromArgb(95, 95, 95), 1.3f);

        g.FillPath(bgBrush, path);
        g.DrawPath(borderPen, path);

        Color ink = card.IsRed ? Color.FromArgb(196, 28, 32) : Color.FromArgb(24, 26, 30);
        using SolidBrush inkBrush = new(ink);
        float indexFontSize = card.Rank == 10 ? 8.5f : 10f;
        using Font indexFont = new("Segoe UI", indexFontSize, FontStyle.Bold);
        using StringFormat indexSf = new(StringFormatFlags.NoWrap | StringFormatFlags.NoClip)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center
        };

        // Indice in alto a sinistra (valore + seme impilati compatti)
        RectangleF topIndexRect = new(rect.X + 1, rect.Y + 3, 22, 15);
        g.DrawString(card.RankLabel, indexFont, inkBrush, topIndexRect, indexSf);
        DrawSuitShape(g, card.Suit, rect.X + 12f, rect.Y + 23f, 8.5f, inkBrush, false);

        // Indice opposto in basso a destra ruotato di 180 gradi
        GraphicsState savedCorner = g.Save();
        g.TranslateTransform(rect.Right, rect.Bottom);
        g.RotateTransform(180f);
        RectangleF botIndexRect = new(1, 3, 22, 15);
        g.DrawString(card.RankLabel, indexFont, inkBrush, botIndexRect, indexSf);
        DrawSuitShape(g, card.Suit, 12f, 23f, 8.5f, inkBrush, false);
        g.Restore(savedCorner);

        // Area centrale stile mazzo reale
        RectangleF inner = new(rect.X + 21f, rect.Y + 12f, rect.Width - 42f, rect.Height - 24f);
        if (card.Rank == 1)
        {
            float aceSize = card.Suit == Suit.Spades ? 34f : 30f;
            DrawSuitShape(g, card.Suit, inner.X + inner.Width / 2f, inner.Y + inner.Height / 2f, aceSize, inkBrush, false);
            if (card.Suit == Suit.Spades)
            {
                using Pen ringPen = new(Color.FromArgb(205, 165, 55), 1.3f);
                g.DrawEllipse(ringPen, inner.X + inner.Width / 2f - 21f, inner.Y + inner.Height / 2f - 21f, 42f, 42f);
            }
        }
        else if (card.Rank >= 11)
        {
            DrawCourtCardArt(g, card, inner, inkBrush);
        }
        else
        {
            DrawNumberCardPips(g, card.Rank, card.Suit, inner, inkBrush);
        }
    }

    private static void DrawNumberCardPips(Graphics g, int rank, Suit suit, RectangleF inner, Brush brush)
    {
        float cx = inner.X + inner.Width / 2f;
        float cy = inner.Y + inner.Height / 2f;
        float lx = inner.X + inner.Width * 0.23f;
        float rx = inner.X + inner.Width * 0.77f;

        float top = inner.Y + inner.Height * 0.11f;
        float midTop = inner.Y + inner.Height * 0.37f;
        float midBot = inner.Y + inner.Height * 0.63f;
        float bot = inner.Y + inner.Height * 0.89f;
        float upperSeven = inner.Y + inner.Height * 0.30f;
        float lowerEight = inner.Y + inner.Height * 0.70f;
        float tenTop = inner.Y + inner.Height * 0.24f;
        float tenBot = inner.Y + inner.Height * 0.76f;

        float pipSize = rank >= 9 ? 11.5f : 13f;

        void Pip(float x, float y, bool flip = false) =>
            DrawSuitShape(g, suit, x, y, pipSize, brush, flip);

        switch (rank)
        {
            case 2:
                Pip(cx, top);
                Pip(cx, bot, true);
                break;
            case 3:
                Pip(cx, top);
                Pip(cx, cy);
                Pip(cx, bot, true);
                break;
            case 4:
                Pip(lx, top); Pip(rx, top);
                Pip(lx, bot, true); Pip(rx, bot, true);
                break;
            case 5:
                Pip(lx, top); Pip(rx, top);
                Pip(cx, cy);
                Pip(lx, bot, true); Pip(rx, bot, true);
                break;
            case 6:
                Pip(lx, top); Pip(rx, top);
                Pip(lx, cy); Pip(rx, cy);
                Pip(lx, bot, true); Pip(rx, bot, true);
                break;
            case 7:
                Pip(lx, top); Pip(rx, top);
                Pip(cx, upperSeven);
                Pip(lx, cy); Pip(rx, cy);
                Pip(lx, bot, true); Pip(rx, bot, true);
                break;
            case 8:
                Pip(lx, top); Pip(rx, top);
                Pip(cx, upperSeven);
                Pip(lx, cy); Pip(rx, cy);
                Pip(cx, lowerEight, true);
                Pip(lx, bot, true); Pip(rx, bot, true);
                break;
            case 9:
                Pip(lx, top); Pip(rx, top);
                Pip(lx, midTop); Pip(rx, midTop);
                Pip(cx, cy);
                Pip(lx, midBot, true); Pip(rx, midBot, true);
                Pip(lx, bot, true); Pip(rx, bot, true);
                break;
            case 10:
                Pip(lx, top); Pip(rx, top);
                Pip(cx, tenTop);
                Pip(lx, midTop); Pip(rx, midTop);
                Pip(lx, midBot, true); Pip(rx, midBot, true);
                Pip(cx, tenBot, true);
                Pip(lx, bot, true); Pip(rx, bot, true);
                break;
        }
    }

    private static void DrawCourtCardArt(Graphics g, Card card, RectangleF inner, Brush inkBrush)
    {
        RectangleF frame = new(inner.X + 2f, inner.Y + 4f, inner.Width - 4f, inner.Height - 8f);

        using SolidBrush creamBrush = new(Color.FromArgb(248, 240, 214));
        using SolidBrush navyBrush = new(Color.FromArgb(30, 62, 125));
        using SolidBrush goldBrush = new(Color.FromArgb(208, 162, 45));
        using Pen framePen = new(Color.FromArgb(165, 130, 45), 1.4f);

        g.FillRectangle(creamBrush, frame);
        g.DrawRectangle(framePen, frame.X, frame.Y, frame.Width, frame.Height);

        // Banda decorativa centrale diagonale stile figura classica
        float midY = frame.Y + frame.Height / 2f;
        using Pen dividerPen = new(Color.FromArgb(190, 155, 65), 1f);
        g.DrawLine(dividerPen, frame.Left + 3f, midY, frame.Right - 3f, midY);

        using Font courtLetterFont = new("Georgia", 18f, FontStyle.Bold);
        using Font crownFont = new("Segoe UI Symbol", 11f, FontStyle.Bold);

        // Metà superiore
        DrawSuitShape(g, card.Suit, frame.X + 11f, frame.Y + 12f, 9f, inkBrush, false);
        DrawCenteredText(g, card.RankLabel, courtLetterFont, card.IsRed ? inkBrush : navyBrush,
            new Rectangle((int)frame.X, (int)(frame.Y + 10), (int)frame.Width, (int)(frame.Height / 2f - 8)));
        if (card.Rank == 13 || card.Rank == 12)
        {
            DrawCenteredText(g, "♛", crownFont, goldBrush,
                new Rectangle((int)frame.X, (int)(frame.Y + 2), (int)frame.Width, 16));
        }

        // Metà inferiore specchiata
        GraphicsState saved = g.Save();
        g.TranslateTransform(frame.X + frame.Width / 2f, frame.Y + frame.Height / 2f);
        g.RotateTransform(180f);
        g.TranslateTransform(-(frame.X + frame.Width / 2f), -(frame.Y + frame.Height / 2f));

        DrawSuitShape(g, card.Suit, frame.X + 11f, frame.Y + 12f, 9f, inkBrush, false);
        DrawCenteredText(g, card.RankLabel, courtLetterFont, card.IsRed ? inkBrush : navyBrush,
            new Rectangle((int)frame.X, (int)(frame.Y + 10), (int)frame.Width, (int)(frame.Height / 2f - 8)));
        if (card.Rank == 13 || card.Rank == 12)
        {
            DrawCenteredText(g, "♛", crownFont, goldBrush,
                new Rectangle((int)frame.X, (int)(frame.Y + 2), (int)frame.Width, 16));
        }
        g.Restore(saved);
    }

    private static void DrawSuitShape(Graphics g, Suit suit, float cx, float cy, float size, Brush brush, bool upsideDown)
    {
        GraphicsState saved = g.Save();
        g.TranslateTransform(cx, cy);
        if (upsideDown)
        {
            g.RotateTransform(180f);
        }

        float r = size * 0.5f;

        switch (suit)
        {
            case Suit.Diamonds:
                {
                    PointF[] pts =
                    {
                        new(0f, -r),
                        new(0.76f * r, 0f),
                        new(0f, r),
                        new(-0.76f * r, 0f)
                    };
                    g.FillPolygon(brush, pts);
                    break;
                }
            case Suit.Hearts:
                {
                    using GraphicsPath heart = new();
                    heart.AddBezier(0f, -0.32f * r, -0.45f * r, -0.98f * r, -1.05f * r, -0.42f * r, -0.98f * r, 0.08f * r);
                    heart.AddBezier(-0.98f * r, 0.08f * r, -0.90f * r, 0.48f * r, -0.35f * r, 0.72f * r, 0f, 0.98f * r);
                    heart.AddBezier(0f, 0.98f * r, 0.35f * r, 0.72f * r, 0.90f * r, 0.48f * r, 0.98f * r, 0.08f * r);
                    heart.AddBezier(0.98f * r, 0.08f * r, 1.05f * r, -0.42f * r, 0.45f * r, -0.98f * r, 0f, -0.32f * r);
                    heart.CloseFigure();
                    g.FillPath(brush, heart);
                    break;
                }
            case Suit.Spades:
                {
                    using GraphicsPath spade = new();
                    spade.AddBezier(0f, -0.98f * r, -0.35f * r, -0.68f * r, -0.98f * r, -0.38f * r, -0.96f * r, 0.06f * r);
                    spade.AddBezier(-0.96f * r, 0.06f * r, -0.94f * r, 0.48f * r, -0.40f * r, 0.68f * r, 0f, 0.24f * r);
                    spade.AddBezier(0f, 0.24f * r, 0.40f * r, 0.68f * r, 0.94f * r, 0.48f * r, 0.96f * r, 0.06f * r);
                    spade.AddBezier(0.96f * r, 0.06f * r, 0.98f * r, -0.38f * r, 0.35f * r, -0.68f * r, 0f, -0.98f * r);
                    spade.CloseFigure();
                    g.FillPath(brush, spade);

                    PointF[] stem =
                    {
                        new(-0.14f * r, 0.20f * r),
                        new(0.14f * r, 0.20f * r),
                        new(0.32f * r, 0.95f * r),
                        new(-0.32f * r, 0.95f * r)
                    };
                    g.FillPolygon(brush, stem);
                    break;
                }
            case Suit.Clubs:
                {
                    float lobe = 0.42f * r;
                    g.FillEllipse(brush, -lobe, -0.90f * r, lobe * 2f, lobe * 2f);
                    g.FillEllipse(brush, -0.84f * r, -0.20f * r, lobe * 2f, lobe * 2f);
                    g.FillEllipse(brush, 0.84f * r - lobe * 2f, -0.20f * r, lobe * 2f, lobe * 2f);
                    g.FillEllipse(brush, -0.25f * r, -0.25f * r, 0.50f * r, 0.50f * r);

                    PointF[] stem =
                    {
                        new(-0.14f * r, 0.16f * r),
                        new(0.14f * r, 0.16f * r),
                        new(0.32f * r, 0.95f * r),
                        new(-0.32f * r, 0.95f * r)
                    };
                    g.FillPolygon(brush, stem);
                    break;
                }
        }

        g.Restore(saved);
    }

    private static void DrawCardBack(Graphics g, Rectangle rect, int remaining, bool highlight, bool showCount = true)
    {
        using GraphicsPath path = CreateRoundedRect(rect, 8);
        using SolidBrush outerBrush = new(Color.FromArgb(250, 249, 245));
        using SolidBrush innerBrush = new(Color.FromArgb(158, 28, 36));
        using Pen borderPen = new(highlight ? Color.FromArgb(245, 205, 75) : Color.FromArgb(65, 65, 65), highlight ? 2.5f : 1.3f);

        g.FillPath(outerBrush, path);

        Rectangle inner = Rectangle.Inflate(rect, -6, -6);
        using GraphicsPath innerPath = CreateRoundedRect(inner, 5);
        g.FillPath(innerBrush, innerPath);

        // Reticolo diagonale stile dorso classico
        GraphicsState saved = g.Save();
        g.SetClip(innerPath);
        using Pen latticePen = new(Color.FromArgb(90, 255, 235, 210), 1f);
        for (int offset = -inner.Height; offset < inner.Width + inner.Height; offset += 10)
        {
            g.DrawLine(latticePen, inner.Left + offset, inner.Top, inner.Left + offset + inner.Height, inner.Bottom);
            g.DrawLine(latticePen, inner.Left + offset, inner.Bottom, inner.Left + offset + inner.Height, inner.Top);
        }
        g.Restore(saved);

        using Pen innerBorderPen = new(Color.FromArgb(235, 215, 165), 1.3f);
        g.DrawPath(innerBorderPen, innerPath);
        g.DrawPath(borderPen, path);

        if (!showCount)
        {
            return;
        }

        // Medaglione centrale con conteggio carte rimanenti
        Rectangle badge = new(rect.X + rect.Width / 2 - 20, rect.Y + rect.Height / 2 - 15, 40, 30);
        using GraphicsPath badgePath = CreateRoundedRect(badge, 6);
        using SolidBrush badgeBg = new(Color.FromArgb(215, 25, 25, 30));
        using Pen badgePen = new(Color.FromArgb(235, 215, 165), 1.2f);
        g.FillPath(badgeBg, badgePath);
        g.DrawPath(badgePen, badgePath);

        using Font countFont = new("Segoe UI", 12.5f, FontStyle.Bold);
        using SolidBrush textBrush = new(Color.White);
        DrawCenteredText(g, remaining.ToString(), countFont, textBrush, badge);
    }

    private static void DrawCenteredText(Graphics g, string text, Font font, Brush brush, Rectangle rect)
    {
        using StringFormat sf = new()
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center
        };
        g.DrawString(text, font, brush, rect, sf);
    }

    private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        int diameter = radius * 2;
        GraphicsPath path = new();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}