using System.Drawing.Drawing2D;
using System.Drawing.Text;
using PuntoVoice.Core;
using InputLanguage = PuntoVoice.Core.InputLanguage;

namespace PuntoVoice.App;

internal enum OverlayVisualState
{
    Hidden = 0,
    Recording = 1,
    Busy = 2,
    Loading = 3,
    Done = 4,
    Info = 5,
    Warning = 6,
    Error = 7
}

internal sealed class StatusOverlayForm : Form
{
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExTopMost = 0x00000008;

    private readonly System.Windows.Forms.Timer _animationTimer;
    private readonly System.Windows.Forms.Timer _hideTimer;
    private readonly Font _titleFont = new("Segoe UI", 10.5f, FontStyle.Bold, GraphicsUnit.Point);
    private readonly Font _subtitleFont = new("Segoe UI", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
    private readonly Font _previewFont = new("Segoe UI", 10f, FontStyle.Regular, GraphicsUnit.Point);
    private readonly Font _badgeFont = new("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Point);
    private readonly Font _aiBadgeFont = new("Segoe UI", 8f, FontStyle.Bold, GraphicsUnit.Point);
    private readonly Font _symbolFont = new("Segoe UI", 12.5f, FontStyle.Bold, GraphicsUnit.Point);

    private OverlayVisualState _visualState = OverlayVisualState.Hidden;
    private string _title = string.Empty;
    private string _subtitle = string.Empty;
    private string _previewText = string.Empty;
    private bool _skipAi;
    private string _badge = string.Empty;
    private InputLanguage? _badgeLanguage;
    private Color _accent = Color.FromArgb(122, 92, 255);
    private double? _progress;
    private float _targetLevel;
    private float _displayLevel;
    private float _phase;
    private float _scale = 1f;
    private Region? _roundedRegion;

    public StatusOverlayForm()
    {
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.FromArgb(24, 24, 30);
        ClientSize = new Size(470, 78);
        DoubleBuffered = true;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        Visible = false;

        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.UserPaint
            | ControlStyles.ResizeRedraw,
            true);

        _animationTimer = new System.Windows.Forms.Timer { Interval = 33 };
        _animationTimer.Tick += (_, _) => OnAnimationTick();

        _hideTimer = new System.Windows.Forms.Timer();
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            HideOverlay();
        };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams createParams = base.CreateParams;
            createParams.ExStyle |= WsExToolWindow | WsExNoActivate | WsExTopMost;
            return createParams;
        }
    }

    public void ShowRecording(InputLanguage language)
    {
        ResetPreview();
        _visualState = OverlayVisualState.Recording;
        _title = "Слушаю…";
        _subtitle = "Отпустите Shift+Space — текст появится в поле";
        _badge = language.ToShortLabel();
        _badgeLanguage = language;
        _accent = Color.FromArgb(255, 92, 92);
        _progress = null;
        _targetLevel = 0f;
        _displayLevel = 0f;
        ShowPersistent();
    }

    public void ShowBusy(string title, InputLanguage? language = null, string? subtitle = null)
    {
        ResetPreview();
        _visualState = OverlayVisualState.Busy;
        _title = title;
        _subtitle = subtitle ?? (language is null
            ? "Офлайн-распознавание TinyASR"
            : $"TinyASR офлайн • {language.Value.ToDisplayName()}");
        _badge = language?.ToShortLabel() ?? string.Empty;
        _badgeLanguage = language;
        _accent = Color.FromArgb(122, 140, 255);
        _progress = null;
        ShowPersistent();
    }

    public void ShowLoading(string title, string subtitle, double? fraction)
    {
        ResetPreview();
        _visualState = OverlayVisualState.Loading;
        _title = title;
        _subtitle = subtitle;
        _badge = string.Empty;
        _badgeLanguage = null;
        _accent = Color.FromArgb(122, 92, 255);
        _progress = fraction;
        ShowPersistent();
    }

    public void ShowTransient(
        string title,
        string subtitle,
        NotificationSeverity severity,
        int durationMs = 2200)
    {
        ResetPreview();
        _visualState = severity switch
        {
            NotificationSeverity.Success => OverlayVisualState.Done,
            NotificationSeverity.Warning => OverlayVisualState.Warning,
            NotificationSeverity.Error => OverlayVisualState.Error,
            _ => OverlayVisualState.Info
        };

        _title = title;
        _subtitle = subtitle;
        _badge = string.Empty;
        _badgeLanguage = null;
        _accent = severity switch
        {
            NotificationSeverity.Success => Color.FromArgb(46, 204, 113),
            NotificationSeverity.Warning => Color.FromArgb(245, 177, 66),
            NotificationSeverity.Error => Color.FromArgb(255, 92, 92),
            _ => Color.FromArgb(122, 140, 255)
        };
        _progress = null;

        ShowWithAutoHide(durationMs);
    }

    public void UpdateLevel(float level)
    {
        _targetLevel = Math.Clamp(level, 0f, 1f);
    }

    public void ShowSkipAiNotice(bool enabled)
    {
        if (_skipAi == enabled)
        {
            return;
        }

        _skipAi = enabled;
        if (_visualState != OverlayVisualState.Recording)
        {
            return;
        }

        _subtitle = enabled
            ? "Ctrl — без ИИ-улучшения"
            : "Отпустите Shift+Space — текст появится в поле";

        if (IsHandleCreated)
        {
            ApplyMetrics();
            if (Visible)
            {
                PositionOnScreen();
            }
        }

        Invalidate();
    }

    public void UpdatePreview(string text)
    {
        if (_visualState != OverlayVisualState.Recording)
        {
            return;
        }

        string preview = NormalizePreview(text);
        if (string.Equals(preview, _previewText, StringComparison.Ordinal))
        {
            return;
        }

        _previewText = preview;
        if (IsHandleCreated)
        {
            ApplyMetrics();
            if (Visible)
            {
                PositionOnScreen();
            }
        }

        Invalidate();
    }

    public void HideOverlay()
    {
        _hideTimer.Stop();
        _animationTimer.Stop();
        ResetPreview();
        _visualState = OverlayVisualState.Hidden;
        _targetLevel = 0f;
        _displayLevel = 0f;
        _progress = null;

        if (Visible)
        {
            Hide();
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _scale = Math.Max(1f, DeviceDpi / 96f);
        ApplyMetrics();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;

        var bounds = new RectangleF(0f, 0f, Width, Height);
        using (var background = new LinearGradientBrush(
                   bounds,
                   Color.FromArgb(32, 32, 40),
                   Color.FromArgb(17, 17, 23),
                   0f))
        {
            graphics.FillRectangle(background, bounds);
        }

        var glowBounds = new RectangleF(0f, 0f, S(200f), Height);
        using (var glow = new LinearGradientBrush(
                   glowBounds,
                   Color.FromArgb(52, _accent.R, _accent.G, _accent.B),
                   Color.FromArgb(0, _accent.R, _accent.G, _accent.B),
                   0f))
        {
            graphics.FillRectangle(glow, glowBounds);
        }

        using (GraphicsPath borderPath = CreateRoundedRectangle(
                   new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f),
                   S(20f)))
        using (var borderPen = new Pen(Color.FromArgb(74, 255, 255, 255), Math.Max(1f, _scale)))
        {
            graphics.DrawPath(borderPen, borderPath);
        }

        const float logicalIconSize = 40f;
        float iconSize = S(logicalIconSize);
        var iconRect = new RectangleF(S(22f), (Height - iconSize) / 2f, iconSize, iconSize);
        DrawIcon(graphics, iconRect);
        DrawTexts(graphics);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animationTimer.Dispose();
            _hideTimer.Dispose();
            _titleFont.Dispose();
            _subtitleFont.Dispose();
            _previewFont.Dispose();
            _badgeFont.Dispose();
            _aiBadgeFont.Dispose();
            _symbolFont.Dispose();
            Region = null;
            _roundedRegion?.Dispose();
            _roundedRegion = null;
        }

        base.Dispose(disposing);
    }

    private void ApplyMetrics()
    {
        bool hasPreview = _previewText.Length > 0;
        int width = S(hasPreview ? (_skipAi ? 668f : 620f) : (_skipAi ? 510f : 470f));
        int height = S(78f);
        if (hasPreview)
        {
            using Graphics graphics = Graphics.FromHwnd(IntPtr.Zero);
            float titleHeight = _titleFont.GetHeight(graphics);
            float subtitleHeight = _subtitleFont.GetHeight(graphics);
            float previewHeight = MeasurePreviewHeight(graphics, GetPreviewTextWidth(width));
            float contentHeight = titleHeight + S(2f) + subtitleHeight + S(5f) + previewHeight;
            int desiredHeight = (int)Math.Ceiling(contentHeight + S(56f));
            int workingAreaHeight = Screen.FromPoint(Cursor.Position).WorkingArea.Height;
            int maxHeight = Math.Max(S(116f), (int)Math.Round(workingAreaHeight * 0.62d));
            height = Math.Clamp(desiredHeight, S(116f), maxHeight);
        }

        ClientSize = new Size(width, height);

        using GraphicsPath path = CreateRoundedRectangle(
            new RectangleF(0f, 0f, width, height),
            S(20f));
        Region? oldRegion = _roundedRegion;
        _roundedRegion = new Region(path);
        Region = _roundedRegion;
        oldRegion?.Dispose();
    }

    private int GetPreviewTextWidth(int formWidth)
    {
        float textLeft = S(76f);
        float skipAiReserve = _skipAi ? S(28f) + S(10f) : 0f;
        float textRight = formWidth - S(20f) - (S(78f) + S(12f)) - skipAiReserve;
        return (int)Math.Max(S(80f), textRight - textLeft);
    }

    private float MeasurePreviewHeight(Graphics graphics, float width)
    {
        if (_previewText.Length == 0)
        {
            return 0f;
        }

        float lineHeight = _previewFont.GetHeight(graphics);
        SizeF measured = graphics.MeasureString(
            _previewText,
            _previewFont,
            new SizeF(Math.Max(1f, width), 10_000f));
        return Math.Max(lineHeight, measured.Height);
    }

    private void ResetPreview()
    {
        _skipAi = false;
        if (_previewText.Length == 0)
        {
            return;
        }

        _previewText = string.Empty;
        if (IsHandleCreated)
        {
            ApplyMetrics();
        }
    }

    private static string NormalizePreview(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        string collapsed = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        const int maxLength = 2000;
        return collapsed.Length <= maxLength ? collapsed : collapsed[..maxLength].TrimEnd() + "…";
    }

    private void ShowPersistent()
    {
        _hideTimer.Stop();
        ShowOverlayCore();
    }

    private void ShowWithAutoHide(int durationMs)
    {
        _hideTimer.Stop();
        _hideTimer.Interval = Math.Max(300, durationMs);
        ShowOverlayCore();
        _hideTimer.Start();
    }

    private void ShowOverlayCore()
    {
        if (!Visible)
        {
            PositionOnScreen();
            Show();
        }

        PositionOnScreen();
        TopMost = true;
        Invalidate();
        UpdateAnimationTimer();
    }

    private void PositionOnScreen()
    {
        Rectangle workingArea = Screen.FromPoint(Cursor.Position).WorkingArea;
        int x = workingArea.Left + (workingArea.Width - Width) / 2;
        int y = workingArea.Bottom - Height - S(56f);
        Location = new Point(x, y);
    }

    private bool IsAnimatedState =>
        _visualState is OverlayVisualState.Recording or OverlayVisualState.Busy or OverlayVisualState.Loading;

    private void UpdateAnimationTimer()
    {
        if (Visible && IsAnimatedState)
        {
            if (!_animationTimer.Enabled)
            {
                _animationTimer.Start();
            }
        }
        else
        {
            _animationTimer.Stop();
        }
    }

    private void OnAnimationTick()
    {
        _phase += 0.12f;
        if (_phase > 10_000f)
        {
            _phase = 0f;
        }

        _displayLevel = Math.Max(_targetLevel, _displayLevel * 0.82f);
        Invalidate();
    }

    private void DrawIcon(Graphics graphics, RectangleF iconRect)
    {
        switch (_visualState)
        {
            case OverlayVisualState.Recording:
                DrawLevelBars(graphics, iconRect);
                break;
            case OverlayVisualState.Busy:
            case OverlayVisualState.Loading:
                DrawSpinner(graphics, iconRect);
                break;
            case OverlayVisualState.Done:
                DrawCheckMark(graphics, iconRect);
                break;
            default:
                DrawSymbol(graphics, iconRect);
                break;
        }
    }

    private void DrawLevelBars(Graphics graphics, RectangleF iconRect)
    {
        const int barCount = 5;
        float barWidth = S(4.5f);
        float gap = S(3.5f);
        float totalWidth = barCount * barWidth + (barCount - 1) * gap;
        float startX = iconRect.X + (iconRect.Width - totalWidth) / 2f;
        float centerY = iconRect.Y + iconRect.Height / 2f;
        float amplitude = 0.22f + Math.Clamp(_displayLevel * 1.8f, 0f, 1f) * 0.78f;

        using var brush = new SolidBrush(_accent);
        for (int index = 0; index < barCount; index++)
        {
            float shape = 0.38f + 0.62f * Math.Abs(MathF.Sin(_phase * 1.7f + index * 0.9f));
            if (index == barCount / 2)
            {
                shape = Math.Min(1f, shape + 0.18f);
            }

            float height = Math.Max(S(4f), iconRect.Height * amplitude * shape);
            float x = startX + index * (barWidth + gap);
            using GraphicsPath bar = CreateRoundedRectangle(
                new RectangleF(x, centerY - height / 2f, barWidth, height),
                barWidth / 2f);
            graphics.FillPath(brush, bar);
        }
    }

    private void DrawSpinner(Graphics graphics, RectangleF iconRect)
    {
        float penWidth = Math.Max(2.5f, iconRect.Width * 0.12f);
        var spinnerRect = RectangleF.Inflate(iconRect, -penWidth, -penWidth);

        using var trackPen = new Pen(Color.FromArgb(52, 255, 255, 255), penWidth);
        graphics.DrawEllipse(trackPen, spinnerRect);

        using var spinnerPen = new Pen(_accent, penWidth)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };

        float startAngle = (_phase * 70f) % 360f;
        graphics.DrawArc(spinnerPen, spinnerRect, startAngle, 110f);
    }

    private void DrawCheckMark(Graphics graphics, RectangleF iconRect)
    {
        using var halo = new SolidBrush(Color.FromArgb(48, _accent));
        graphics.FillEllipse(halo, iconRect);

        float penWidth = Math.Max(2.5f, iconRect.Width * 0.11f);
        using var pen = new Pen(Color.FromArgb(240, 255, 255, 255), penWidth)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        float x = iconRect.X;
        float y = iconRect.Y;
        float width = iconRect.Width;
        float height = iconRect.Height;
        PointF[] points =
        {
            new(x + width * 0.27f, y + height * 0.52f),
            new(x + width * 0.44f, y + height * 0.68f),
            new(x + width * 0.74f, y + height * 0.34f)
        };
        graphics.DrawLines(pen, points);
    }

    private void DrawSymbol(Graphics graphics, RectangleF iconRect)
    {
        using var circle = new SolidBrush(_accent);
        graphics.FillEllipse(circle, iconRect);

        string symbol = _visualState switch
        {
            OverlayVisualState.Warning => "!",
            OverlayVisualState.Error => "×",
            _ => "i"
        };

        using var format = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center
        };
        using var textBrush = new SolidBrush(Color.White);
        var textRect = new RectangleF(iconRect.X, iconRect.Y - S(1f), iconRect.Width, iconRect.Height);
        graphics.DrawString(symbol, _symbolFont, textBrush, textRect, format);
    }

    private void DrawFlag(Graphics graphics, RectangleF flagRect, InputLanguage language)
    {
        float radius = Math.Max(2f, S(3f));
        GraphicsState state = graphics.Save();
        try
        {
            using GraphicsPath clipPath = CreateRoundedRectangle(flagRect, radius);
            graphics.SetClip(clipPath, CombineMode.Intersect);

            if (language == InputLanguage.Russian)
            {
                float stripeHeight = flagRect.Height / 3f;
                using var white = new SolidBrush(Color.FromArgb(255, 255, 255, 255));
                using var blue = new SolidBrush(Color.FromArgb(255, 0, 57, 166));
                using var red = new SolidBrush(Color.FromArgb(255, 213, 43, 30));
                graphics.FillRectangle(white, flagRect.X, flagRect.Y, flagRect.Width, stripeHeight + 0.5f);
                graphics.FillRectangle(blue, flagRect.X, flagRect.Y + stripeHeight, flagRect.Width, stripeHeight + 0.5f);
                graphics.FillRectangle(red, flagRect.X, flagRect.Y + stripeHeight * 2f, flagRect.Width, stripeHeight + 0.5f);
            }
            else
            {
                // Упрощённый флаг США: 13 полос и синий кантон со звёздами.
                float stripeHeight = flagRect.Height / 13f;
                using var white = new SolidBrush(Color.FromArgb(255, 255, 255, 255));
                using var red = new SolidBrush(Color.FromArgb(255, 178, 34, 52));
                graphics.FillRectangle(white, flagRect);
                for (int stripe = 0; stripe < 13; stripe += 2)
                {
                    graphics.FillRectangle(
                        red,
                        flagRect.X,
                        flagRect.Y + stripe * stripeHeight,
                        flagRect.Width,
                        stripeHeight + 0.6f);
                }

                var canton = new RectangleF(
                    flagRect.X,
                    flagRect.Y,
                    flagRect.Width * 0.44f,
                    flagRect.Height * 7f / 13f + 0.3f);
                using var navy = new SolidBrush(Color.FromArgb(255, 60, 59, 110));
                graphics.FillRectangle(navy, canton);

                using var starBrush = new SolidBrush(Color.White);
                float starRadius = Math.Max(0.7f, flagRect.Height * 0.045f);
                for (int row = 0; row < 3; row++)
                {
                    for (int column = 0; column < 4; column++)
                    {
                        float starX = canton.X + canton.Width * (0.17f + column * 0.22f);
                        float starY = canton.Y + canton.Height * (0.22f + row * 0.28f);
                        graphics.FillEllipse(
                            starBrush,
                            starX - starRadius,
                            starY - starRadius,
                            starRadius * 2f,
                            starRadius * 2f);
                    }
                }
            }
        }
        finally
        {
            graphics.Restore(state);
        }

        using GraphicsPath borderPath = CreateRoundedRectangle(flagRect, radius);
        using var borderPen = new Pen(Color.FromArgb(110, 255, 255, 255), Math.Max(1f, _scale * 0.8f));
        graphics.DrawPath(borderPen, borderPath);
    }

    private void DrawAiDisabledIcon(Graphics graphics, RectangleF rect)
    {
        Color red = Color.FromArgb(255, 92, 92);
        using var fill = new SolidBrush(Color.FromArgb(90, 46, 24, 28));
        using var ringPen = new Pen(red, Math.Max(1.8f, S(2f)));
        graphics.FillEllipse(fill, rect);
        graphics.DrawEllipse(ringPen, rect);

        using var textBrush = new SolidBrush(Color.FromArgb(250, 255, 255, 255));
        using var format = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center
        };
        graphics.DrawString("AI", _aiBadgeFont, textBrush, rect, format);

        float inset = rect.Width * 0.14f;
        using var slashPen = new Pen(red, Math.Max(2f, S(2.4f)));
        graphics.DrawLine(
            slashPen,
            rect.Left + inset,
            rect.Top + inset,
            rect.Right - inset,
            rect.Bottom - inset);
    }

    private void DrawTexts(Graphics graphics)
    {
        bool hasProgress = _visualState == OverlayVisualState.Loading && _progress is not null;
        string badgeText = hasProgress
            ? $"{Math.Clamp(_progress!.Value, 0d, 1d) * 100d:F0}%"
            : _badge;

        bool showFlag = !hasProgress && badgeText.Length > 0 && _badgeLanguage is not null;
        float rightPadding = S(20f);
        float badgeWidth = hasProgress ? S(58f) : showFlag ? S(78f) : S(46f);
        float badgeHeight = S(28f);
        float badgeReserve = badgeText.Length > 0 ? badgeWidth + S(12f) : 0f;
        float aiBadgeSize = S(28f);
        float skipAiReserve = _skipAi ? aiBadgeSize + S(10f) : 0f;
        float textLeft = S(76f);
        float textRight = Width - rightPadding - badgeReserve - skipAiReserve;
        float textWidth = Math.Max(S(60f), textRight - textLeft);

        bool hasPreview = _previewText.Length > 0;
        float titleHeight = _titleFont.GetHeight(graphics);
        float subtitleHeight = _subtitleFont.GetHeight(graphics);
        float previewHeight = hasPreview ? MeasurePreviewHeight(graphics, textWidth) : 0f;
        float lineGap = S(2f);
        float previewGap = hasPreview ? S(5f) : 0f;
        float totalHeight = titleHeight + lineGap + subtitleHeight + previewGap + previewHeight;
        float top = Math.Max(
            S(12f),
            (Height - totalHeight) / 2f - (hasProgress ? S(3f) : 0f));

        using var titleBrush = new SolidBrush(Color.FromArgb(245, 255, 255, 255));
        using var subtitleBrush = new SolidBrush(Color.FromArgb(190, 255, 255, 255));
        using var previewBrush = new SolidBrush(Color.FromArgb(240, 255, 255, 255));
        using var textFormat = new StringFormat(StringFormatFlags.NoWrap)
        {
            Trimming = StringTrimming.EllipsisCharacter,
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center
        };
        using var previewFormat = new StringFormat(StringFormatFlags.LineLimit)
        {
            Trimming = StringTrimming.EllipsisCharacter,
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Near
        };

        graphics.DrawString(
            _title,
            _titleFont,
            titleBrush,
            new RectangleF(textLeft, top, textWidth, titleHeight + S(2f)),
            textFormat);

        float subtitleTop = top + titleHeight + lineGap;
        graphics.DrawString(
            _subtitle,
            _subtitleFont,
            subtitleBrush,
            new RectangleF(textLeft, subtitleTop, textWidth, subtitleHeight + S(2f)),
            textFormat);

        if (hasPreview)
        {
            float previewTop = subtitleTop + subtitleHeight + previewGap;
            float availableHeight = Math.Max(previewHeight + S(2f), Height - previewTop - S(10f));
            graphics.DrawString(
                _previewText,
                _previewFont,
                previewBrush,
                new RectangleF(textLeft, previewTop, textWidth, availableHeight),
                previewFormat);
        }

        if (_skipAi)
        {
            float aiX = Width - rightPadding - badgeReserve - aiBadgeSize;
            DrawAiDisabledIcon(
                graphics,
                new RectangleF(aiX, (Height - aiBadgeSize) / 2f, aiBadgeSize, aiBadgeSize));
        }

        if (badgeText.Length > 0)
        {
            var badgeRect = new RectangleF(
                Width - rightPadding - badgeWidth,
                (Height - badgeHeight) / 2f,
                badgeWidth,
                badgeHeight);

            using GraphicsPath badgePath = CreateRoundedRectangle(badgeRect, badgeHeight / 2f);
            using var badgeFill = new SolidBrush(Color.FromArgb(50, _accent.R, _accent.G, _accent.B));
            using var badgeBorder = new Pen(
                Color.FromArgb(130, _accent.R, _accent.G, _accent.B),
                Math.Max(1f, _scale));
            graphics.FillPath(badgeFill, badgePath);
            graphics.DrawPath(badgeBorder, badgePath);

            using var badgeBrush = new SolidBrush(Color.FromArgb(245, 255, 255, 255));
            using var badgeFormat = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center
            };

            if (showFlag)
            {
                float flagWidth = S(24f);
                float flagHeight = S(16f);
                var flagRect = new RectangleF(
                    badgeRect.X + S(10f),
                    badgeRect.Y + (badgeRect.Height - flagHeight) / 2f,
                    flagWidth,
                    flagHeight);
                DrawFlag(graphics, flagRect, _badgeLanguage!.Value);

                var textRect = new RectangleF(
                    flagRect.Right + S(4f),
                    badgeRect.Y,
                    badgeRect.Right - S(8f) - (flagRect.Right + S(4f)),
                    badgeRect.Height);
                graphics.DrawString(badgeText, _badgeFont, badgeBrush, textRect, badgeFormat);
            }
            else
            {
                graphics.DrawString(badgeText, _badgeFont, badgeBrush, badgeRect, badgeFormat);
            }
        }

        if (hasProgress)
        {
            float fraction = (float)Math.Clamp(_progress!.Value, 0d, 1d);
            float barX = textLeft;
            float barY = Height - S(11f);
            float barWidth = Math.Max(S(40f), Width - textLeft - rightPadding);
            float barHeight = S(4f);

            using (GraphicsPath trackPath = CreateRoundedRectangle(
                       new RectangleF(barX, barY, barWidth, barHeight),
                       barHeight / 2f))
            using (var trackBrush = new SolidBrush(Color.FromArgb(40, 255, 255, 255)))
            {
                graphics.FillPath(trackBrush, trackPath);
            }

            if (fraction > 0f)
            {
                using GraphicsPath progressPath = CreateRoundedRectangle(
                    new RectangleF(barX, barY, Math.Max(barHeight, barWidth * fraction), barHeight),
                    barHeight / 2f);
                using var progressBrush = new SolidBrush(_accent);
                graphics.FillPath(progressBrush, progressPath);
            }
        }
    }

    private int S(float logicalPixels) => (int)MathF.Round(logicalPixels * _scale);

    private static GraphicsPath CreateRoundedRectangle(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float diameter = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        if (diameter <= 0f)
        {
            path.AddRectangle(rect);
            return path;
        }

        path.AddArc(rect.X, rect.Y, diameter, diameter, 180f, 90f);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270f, 90f);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0f, 90f);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90f, 90f);
        path.CloseFigure();
        return path;
    }
}
