using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace MovieManager.Modules.Media.Views;

/// <summary>
/// Temporarily reparents the active MPV child window into a small always-on-top WPF window.
/// The original native parent and styles are restored when this window closes.
/// </summary>
public partial class PictureInPictureWindow : Window
{
    private const int GwlStyle = -16;
    private const long WsChild = 0x40000000L;
    private const long WsPopup = unchecked((long)0x80000000);
    private const long WsVisible = 0x10000000L;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    private readonly IntPtr _videoHandle;
    private readonly Func<Task>? _togglePause;
    private IntPtr _originalParent;
    private IntPtr _originalStyle;
    private bool _attached;

    public PictureInPictureWindow(IntPtr videoHandle, Func<Task>? togglePause = null)
    {
        if (videoHandle == IntPtr.Zero) throw new ArgumentException("The MPV video handle is invalid.", nameof(videoHandle));
        InitializeComponent();
        _videoHandle = videoHandle;
        _togglePause = togglePause;
        SourceInitialized += (_, _) => AttachVideo();
        SizeChanged += (_, _) => ResizeVideo();
        Closed += (_, _) => RestoreVideo();
    }

    private async void PauseResume_Click(object sender, RoutedEventArgs e)
    {
        if (_togglePause is null) return;
        try { await _togglePause(); }
        catch (Exception ex)
        {
            MovieManager.Localization.LocalizedMessageBox.Show(ex.Message, "Picture in Picture",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ReturnToPlayer_Click(object sender, RoutedEventArgs e) => Close();

    private void AttachVideo()
    {
        if (_attached) return;
        var target = new WindowInteropHelper(this).Handle;
        if (target == IntPtr.Zero) throw new InvalidOperationException("Could not create the picture-in-picture window handle.");

        _originalParent = GetParent(_videoHandle);
        _originalStyle = GetWindowLongPtr(_videoHandle, GwlStyle);
        var style = _originalStyle.ToInt64();
        var childStyle = (style | WsChild | WsVisible) & ~WsPopup;
        SetWindowLongPtr(_videoHandle, GwlStyle, new IntPtr(childStyle));

        Marshal.SetLastPInvokeError(0);
        var previous = SetParent(_videoHandle, target);
        if (previous == IntPtr.Zero && Marshal.GetLastPInvokeError() != 0)
        {
            SetWindowLongPtr(_videoHandle, GwlStyle, _originalStyle);
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not move the video surface into picture-in-picture mode.");
        }

        _attached = true;
        ResizeVideo();
    }

    private void ResizeVideo()
    {
        if (!_attached || _videoHandle == IntPtr.Zero) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || VideoSurface.ActualWidth <= 0 || VideoSurface.ActualHeight <= 0) return;
        var origin = VideoSurface.TransformToAncestor(this).Transform(new Point(0, 0));
        var dpi = VisualTreeHelper.GetDpi(this);
        var x = (int)Math.Round(origin.X * dpi.DpiScaleX);
        var y = (int)Math.Round(origin.Y * dpi.DpiScaleY);
        var width = Math.Max(1, (int)Math.Round(VideoSurface.ActualWidth * dpi.DpiScaleX));
        var height = Math.Max(1, (int)Math.Round(VideoSurface.ActualHeight * dpi.DpiScaleY));
        SetWindowPos(_videoHandle, IntPtr.Zero, x, y, width, height,
            SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
    }

    private void RestoreVideo()
    {
        if (!_attached || _videoHandle == IntPtr.Zero) return;
        try
        {
            SetParent(_videoHandle, _originalParent);
            SetWindowLongPtr(_videoHandle, GwlStyle, _originalStyle);
            SetWindowPos(_videoHandle, IntPtr.Zero, 0, 0, 1, 1,
                SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
        }
        finally { _attached = false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetParent(IntPtr child, IntPtr newParent);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    private static IntPtr GetWindowLongPtr(IntPtr hwnd, int index) => IntPtr.Size == 8
        ? GetWindowLongPtr64(hwnd, index) : new IntPtr(GetWindowLong32(hwnd, index));
    private static IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value) => IntPtr.Size == 8
        ? SetWindowLongPtr64(hwnd, index, value) : new IntPtr(SetWindowLong32(hwnd, index, value.ToInt32()));
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)] private static extern IntPtr GetWindowLongPtr64(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] private static extern IntPtr SetWindowLongPtr64(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)] private static extern int GetWindowLong32(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)] private static extern int SetWindowLong32(IntPtr hwnd, int index, int value);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
}
