using System.Drawing;
using System.Globalization;

namespace CodexQuotaTray;

internal sealed class NativeUpdateWindow : IDisposable
{
    private const nuint AnimationTimer = 1;
    private const float Width = 336f, Padding = 16f;
    private static readonly Color Accent = Color.FromArgb(0x39, 0x90, 0xE0);
    private static readonly Color Success = Color.FromArgb(0x3D, 0xDC, 0x84);
    private static readonly Color ErrorColor = Color.FromArgb(0xFF, 0x7A, 0x72);
    private static readonly Color Track = Color.FromArgb(0x23, 0x2B, 0x38);
    private static readonly Color ButtonFill = Color.FromArgb(0x1E, 0x26, 0x34);
    private static readonly Color ButtonPrimary = Color.FromArgb(0x26, 0x65, 0xB0);

    private enum Mode { Progress, UpToDate, Error }

    private readonly NativeWindow _window;
    private int _dpi = 96;
    private float _height = 138f;
    private float _phase;
    private bool _animating, _positioned, _tracking;
    private int _hover; // 0 none, 1 closeX, 2 primaryBtn, 3 secondaryBtn
    private Mode _mode = Mode.Progress;
    private string _status = "正在检查更新…";
    private string _detail = "正在连接更新服务…";
    private string? _percentText;
    private double? _fraction;
    private bool _canCancel = true;
    private RectangleF _closeRect, _primaryRect, _secondaryRect;
    private Point? _dragStart;
    private Point _dragOrigin;
    private long _downloadStartTick;

    internal NativeUpdateWindow()
    {
        _window = new NativeWindow("QuotaTray 检查更新", Win32.ExLayered | Win32.ExToolWindow | Win32.ExTopmost);
        _window.MessageReceived = OnMessage;
    }

    internal event Action? CancelRequested;
    internal event Action? RetryRequested;
    internal bool IsVisible => _window.IsVisible;

    internal void ShowProgress(UpdateProgress progress, bool showWindow)
    {
        _mode = Mode.Progress;
        _fraction = progress.Fraction;
        _canCancel = progress.Stage != UpdateStage.Installing;
        switch (progress.Stage)
        {
            case UpdateStage.Checking:
                _downloadStartTick = 0;
                _status = "正在检查更新…";
                _detail = "正在连接更新服务…";
                _percentText = null;
                break;
            case UpdateStage.Downloading:
                if (_downloadStartTick == 0) _downloadStartTick = Environment.TickCount64;
                _status = $"正在下载 {progress.Tag}";
                var pct = (int)Math.Round((progress.Fraction ?? 0) * 100);
                _percentText = $"{pct}%";
                _detail = FormatDownloadDetail(progress.BytesReceived ?? 0, progress.TotalBytes ?? 0);
                break;
            case UpdateStage.Verifying:
                _status = $"正在校验 {progress.Tag}…";
                _detail = "正在验证安装包签名与完整性…";
                _percentText = "100%";
                _fraction = null;
                break;
            case UpdateStage.Installing:
                _status = $"正在安装 {progress.Tag}…";
                _detail = "即将替换程序并自动重启…";
                _percentText = null;
                _fraction = null;
                break;
        }
        SetAnimating(_fraction is null);
        if (showWindow) ShowOrRedraw();
        else if (IsVisible) Redraw();
    }

    internal void ShowUpToDate()
    {
        _mode = Mode.UpToDate;
        _status = "已是最新版本";
        _detail = $"当前已是最新稳定版 v{ReleaseUpdater.Current}。";
        _percentText = null;
        _fraction = 1;
        _canCancel = false;
        SetAnimating(false);
        ShowOrRedraw();
    }

    internal void ShowError(string message)
    {
        _mode = Mode.Error;
        _status = "更新未完成";
        _detail = string.IsNullOrWhiteSpace(message) ? "检查更新时发生未知错误。" : message;
        _percentText = null;
        _fraction = null;
        _canCancel = false;
        SetAnimating(false);
        ShowOrRedraw();
    }

    internal void ShowIfHidden()
    {
        ShowOrRedraw();
    }

    internal void Hide()
    {
        SetAnimating(false);
        _dragStart = null;
        if (Win32.GetCapture() == _window.Handle) Win32.ReleaseCapture();
        _window.Hide();
    }

    private void ShowOrRedraw()
    {
        if (!_positioned)
        {
            var area = Win32.WorkArea(Win32.Cursor);
            _dpi = Win32.Dpi(_window.Handle);
            _height = MeasureHeight();
            var size = PixelSize;
            var margin = Win32.Px(16, _dpi);
            var pos = new Point(
                Math.Max(area.Left + margin, area.Right - size.Width - margin),
                Math.Max(area.Top + margin, area.Bottom - size.Height - margin));
            Render(new Rectangle(pos, size));
            _positioned = true;
        }
        else
        {
            Redraw();
        }
        if (!IsVisible) _window.Show();
        Win32.SetForegroundWindow(_window.Handle);
    }

    private void Redraw()
    {
        var newHeight = MeasureHeight();
        var current = _window.Bounds;
        var oldBottom = current.Bottom;
        _height = newHeight;
        var size = PixelSize;
        var area = Win32.WorkArea(current.Location);
        var x = Math.Clamp(current.Left, area.Left, Math.Max(area.Left, area.Right - size.Width));
        var y = Math.Clamp(oldBottom - size.Height, area.Top, Math.Max(area.Top, area.Bottom - size.Height));
        Render(new Rectangle(new Point(x, y), size));
    }

    private Size PixelSize => new(Win32.Px(Width, _dpi), Win32.Px(_height, _dpi));

    private float MeasureHeight()
    {
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        using var font = new Font("Segoe UI", 12, GraphicsUnit.Pixel);
        var detailHeight = Math.Max(18f, g.MeasureString(_detail, font, (int)(Width - Padding * 2)).Height);
        // Header (38) + Status (22) + Bar (14 if progress/upToDate else 4) + Detail + Buttons (40) + BottomPad (10)
        var barBlock = _mode == Mode.Error ? 6f : 18f;
        return Math.Clamp(38f + 22f + barBlock + detailHeight + 48f, 128f, 240f);
    }

    private string FormatDownloadDetail(long received, long total)
    {
        var recMb = received / (1024d * 1024d);
        var totMb = total / (1024d * 1024d);
        var baseText = string.Create(CultureInfo.InvariantCulture, $"{recMb:0.00} MB / {totMb:0.00} MB");
        var elapsed = (Environment.TickCount64 - _downloadStartTick) / 1000d;
        if (elapsed >= 0.4 && received > 0)
        {
            var speed = received / elapsed;
            var speedText = speed >= 1024 * 1024
                ? string.Create(CultureInfo.InvariantCulture, $"{speed / (1024 * 1024):0.0} MB/s")
                : string.Create(CultureInfo.InvariantCulture, $"{speed / 1024:0} KB/s");
            return $"{baseText}  ·  {speedText}";
        }
        return baseText;
    }

    private void SetAnimating(bool enabled)
    {
        if (_animating == enabled) return;
        _animating = enabled;
        if (enabled) Win32.SetTimer(_window.Handle, AnimationTimer, 33);
        else Win32.KillTimer(_window.Handle, AnimationTimer);
    }

    private void Render(Rectangle bounds)
    {
        var h = _height;
        Surface.Render(_window, bounds, _dpi, g =>
        {
            Surface.Rounded(g, new RectangleF(0.5f, 0.5f, Width - 1, h - 1), 12, Surface.Panel, Surface.Outline);

            // Header
            Surface.Text(g, "检查更新", new RectangleF(Padding, 10, 140, 22), 14, Surface.TextColor, bold: true);
            Surface.Text(g, $"v{ReleaseUpdater.Current}", new RectangleF(Padding + 68, 11, 80, 20), 12, Surface.Muted);

            _closeRect = new RectangleF(Width - Padding - 22, 10, 22, 22);
            if (_mode != Mode.Progress || _canCancel)
            {
                if (_hover == 1) Surface.Rounded(g, _closeRect, 6, Surface.Hover);
                Surface.Text(g, "×", _closeRect, 15, _hover == 1 ? Surface.TextColor : Surface.Muted, align: StringAlignment.Center);
            }
            else
            {
                _closeRect = RectangleF.Empty;
            }
            Surface.Line(g, Surface.Divider, Padding, 38, Width - Padding, 38);

            // Status row
            var y = 46f;
            var statusColor = _mode switch
            {
                Mode.UpToDate => Success,
                Mode.Error => ErrorColor,
                _ => Surface.TextColor
            };
            Surface.Text(g, _status, new RectangleF(Padding, y, Width - Padding * 2 - 48, 20), 13, statusColor, bold: true);
            if (!string.IsNullOrEmpty(_percentText))
            {
                Surface.Text(g, _percentText, new RectangleF(Width - Padding - 52, y, 52, 20), 13, Surface.TextColor,
                    bold: true, align: StringAlignment.Far);
            }
            y += 24f;

            // Progress bar
            if (_mode != Mode.Error)
            {
                var bar = new RectangleF(Padding, y, Width - Padding * 2, 7f);
                Surface.Rounded(g, bar, 3.5f, Track);
                var fill = _mode == Mode.UpToDate ? Success : Accent;
                if (_fraction is { } f)
                {
                    var fillWidth = (float)(bar.Width * Math.Clamp(f, 0, 1));
                    if (fillWidth >= 3f) Surface.Rounded(g, new RectangleF(bar.X, bar.Y, fillWidth, bar.Height), 3.5f, fill);
                }
                else
                {
                    var segW = bar.Width * 0.34f;
                    var x = bar.X - segW + (bar.Width + segW) * _phase;
                    var left = Math.Max(bar.X, x);
                    var right = Math.Min(bar.Right, x + segW);
                    if (right - left >= 3f)
                        Surface.Rounded(g, new RectangleF(left, bar.Y, right - left, bar.Height), 3.5f, fill);
                }
                y += 15f;
            }
            else
            {
                y += 4f;
            }

            // Detail text
            var detailHeight = h - y - 44f;
            Surface.Text(g, _detail, new RectangleF(Padding, y, Width - Padding * 2, Math.Max(18f, detailHeight)),
                12, _mode == Mode.Error ? Color.FromArgb(0xF5, 0xB7, 0xB1) : Surface.Muted, wrap: true);

            // Footer buttons
            _primaryRect = RectangleF.Empty;
            _secondaryRect = RectangleF.Empty;
            var btnY = h - 38f;
            const float btnH = 26f, btnW = 68f;
            if (_mode == Mode.Progress)
            {
                if (_canCancel)
                {
                    _primaryRect = new RectangleF(Width - Padding - btnW, btnY, btnW, btnH);
                    DrawButton(g, _primaryRect, "取消", primary: false, hovered: _hover == 2);
                }
            }
            else if (_mode == Mode.UpToDate)
            {
                _primaryRect = new RectangleF(Width - Padding - btnW, btnY, btnW, btnH);
                DrawButton(g, _primaryRect, "关闭", primary: true, hovered: _hover == 2);
            }
            else
            {
                _primaryRect = new RectangleF(Width - Padding - btnW, btnY, btnW, btnH);
                _secondaryRect = new RectangleF(_primaryRect.Left - 8 - btnW, btnY, btnW, btnH);
                DrawButton(g, _secondaryRect, "关闭", primary: false, hovered: _hover == 3);
                DrawButton(g, _primaryRect, "重试", primary: true, hovered: _hover == 2);
            }
        });
    }

    private static void DrawButton(Graphics g, RectangleF rect, string label, bool primary, bool hovered)
    {
        var fill = primary
            ? (hovered ? Color.FromArgb(0x31, 0x76, 0xC9) : ButtonPrimary)
            : (hovered ? Surface.Hover : ButtonFill);
        Surface.Rounded(g, rect, 6, fill, Surface.Divider);
        Surface.Text(g, label, rect, 12, Surface.TextColor, bold: primary, align: StringAlignment.Center);
    }

    private int Hit(Point screen)
    {
        var pt = Win32.LogicalPoint(screen, _window.Bounds, _dpi);
        if (_closeRect.Contains(pt)) return 1;
        if (_primaryRect.Contains(pt)) return 2;
        if (_secondaryRect.Contains(pt)) return 3;
        return 0;
    }

    private nint? OnMessage(uint message, nuint parameter, nint data)
    {
        switch (message)
        {
            case Win32.Timer when parameter == AnimationTimer:
                _phase = (_phase + 0.032f) % 1f;
                if (IsVisible) Render(_window.Bounds);
                return 0;
            case Win32.MouseMove:
                var pos = Win32.MessagePosition;
                if (_dragStart is { } start)
                {
                    _window.Move(new Point(_dragOrigin.X + pos.X - start.X, _dragOrigin.Y + pos.Y - start.Y));
                    return 0;
                }
                if (!_tracking)
                {
                    _tracking = true;
                    Win32.TrackMouse(_window.Handle, hover: false);
                }
                var h = Hit(pos);
                if (h != _hover)
                {
                    _hover = h;
                    if (IsVisible) Render(_window.Bounds);
                }
                return 0;
            case Win32.MouseLeave:
                _tracking = false;
                if (_hover != 0)
                {
                    _hover = 0;
                    if (IsVisible) Render(_window.Bounds);
                }
                return 0;
            case Win32.LeftDown:
                var down = Win32.MessagePosition;
                var hit = Hit(down);
                if (hit == 0)
                {
                    _dragStart = down;
                    _dragOrigin = _window.Bounds.Location;
                    Win32.SetCapture(_window.Handle);
                }
                else
                {
                    HandleClick(hit);
                }
                return 0;
            case Win32.LeftUp:
            case Win32.CaptureChanged:
                if (_dragStart is not null)
                {
                    _dragStart = null;
                    if (Win32.GetCapture() == _window.Handle) Win32.ReleaseCapture();
                }
                return 0;
            case Win32.KeyDown when parameter == 27:
                DismissOrCancel();
                return 0;
            case Win32.KeyDown when parameter == 13 && _mode != Mode.Progress:
                if (_mode == Mode.Error) RetryRequested?.Invoke();
                else Hide();
                return 0;
            case Win32.Close:
                DismissOrCancel();
                return 0;
            case Win32.DpiChanged:
                _dpi = Win32.Low(parameter);
                if (IsVisible) Redraw();
                return 0;
            default:
                return null;
        }
    }

    private void HandleClick(int hit)
    {
        if (hit == 1)
        {
            DismissOrCancel();
        }
        else if (hit == 2)
        {
            if (_mode == Mode.Progress) CancelRequested?.Invoke();
            else if (_mode == Mode.UpToDate) Hide();
            else RetryRequested?.Invoke();
        }
        else if (hit == 3)
        {
            Hide();
        }
    }

    private void DismissOrCancel()
    {
        if (_mode == Mode.Progress)
        {
            if (_canCancel) CancelRequested?.Invoke();
        }
        else
        {
            Hide();
        }
    }

    public void Dispose()
    {
        SetAnimating(false);
        _window.Dispose();
    }
}
