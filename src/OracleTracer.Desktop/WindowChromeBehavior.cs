using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

[assembly: InternalsVisibleTo("OracleTracer.Tests")]

namespace OracleTracer;

public static class WindowChromeBehavior
{
    public const double TitleBarHeight = 36.0;
    public const double ResizableBorderThickness = 6.0;

    private const int WmGetMinMaxInfo = 0x0024;
    private const int MonitorDefaultToNearest = 0x00000002;

    public static readonly DependencyProperty EnableCustomChromeProperty =
        DependencyProperty.RegisterAttached(
            "EnableCustomChrome",
            typeof(bool),
            typeof(WindowChromeBehavior),
            new PropertyMetadata(false, OnEnableCustomChromeChanged));

    public static readonly DependencyProperty ShowThemeToggleProperty =
        DependencyProperty.RegisterAttached(
            "ShowThemeToggle",
            typeof(bool),
            typeof(WindowChromeBehavior),
            new PropertyMetadata(false));

    public static readonly DependencyProperty TitleVersionTextProperty =
        DependencyProperty.RegisterAttached(
            "TitleVersionText",
            typeof(string),
            typeof(WindowChromeBehavior),
            new PropertyMetadata(string.Empty));

    public static string ApplicationTitle { get; } =
        GetApplicationTitle(typeof(WindowChromeBehavior).Assembly);

    public static string ApplicationVersionText { get; } =
        GetApplicationVersionText(typeof(WindowChromeBehavior).Assembly);

    private static readonly DependencyProperty ControllerProperty =
        DependencyProperty.RegisterAttached(
            "Controller",
            typeof(WindowChromeController),
            typeof(WindowChromeBehavior),
            new PropertyMetadata(null));

    public static bool GetEnableCustomChrome(DependencyObject element)
    {
        if (element is null)
        {
            throw new ArgumentNullException(nameof(element));
        }

        return (bool)element.GetValue(EnableCustomChromeProperty);
    }

    public static void SetEnableCustomChrome(DependencyObject element, bool value)
    {
        if (element is null)
        {
            throw new ArgumentNullException(nameof(element));
        }

        element.SetValue(EnableCustomChromeProperty, value);
    }

    public static bool GetShowThemeToggle(DependencyObject element)
    {
        if (element is null)
        {
            throw new ArgumentNullException(nameof(element));
        }

        return (bool)element.GetValue(ShowThemeToggleProperty);
    }

    public static void SetShowThemeToggle(DependencyObject element, bool value)
    {
        if (element is null)
        {
            throw new ArgumentNullException(nameof(element));
        }

        element.SetValue(ShowThemeToggleProperty, value);
    }

    public static string GetTitleVersionText(DependencyObject element)
    {
        if (element is null)
        {
            throw new ArgumentNullException(nameof(element));
        }

        return (string)element.GetValue(TitleVersionTextProperty);
    }

    public static void SetTitleVersionText(DependencyObject element, string value)
    {
        if (element is null)
        {
            throw new ArgumentNullException(nameof(element));
        }

        element.SetValue(TitleVersionTextProperty, value);
    }

    internal static string GetApplicationTitle(Assembly assembly)
    {
        if (assembly is null)
        {
            throw new ArgumentNullException(nameof(assembly));
        }

        string? product = assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product?.Trim();
        if (!string.IsNullOrWhiteSpace(product))
        {
            return product!;
        }

        string? title = assembly.GetCustomAttribute<AssemblyTitleAttribute>()?.Title?.Trim();
        if (!string.IsNullOrWhiteSpace(title))
        {
            return title!;
        }

        return assembly.GetName().Name ?? string.Empty;
    }

    internal static string GetApplicationVersionText(Assembly assembly)
    {
        if (assembly is null)
        {
            throw new ArgumentNullException(nameof(assembly));
        }

        return FormatVersionText(
            assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);
    }

    internal static string FormatVersionText(string? informationalVersion)
    {
        if (string.IsNullOrWhiteSpace(informationalVersion))
        {
            return string.Empty;
        }

        string version = informationalVersion!.Trim();
        int plusIndex = version.IndexOf('+');
        if (plusIndex >= 0)
        {
            version = version.Substring(0, plusIndex).Trim();
        }

        if (version.Length == 0)
        {
            return string.Empty;
        }

        return version.StartsWith("v", StringComparison.OrdinalIgnoreCase)
            ? version
            : "v" + version;
    }

    public static WindowChrome CreateWindowChrome(ResizeMode resizeMode, WindowState windowState = WindowState.Normal) =>
        new()
        {
            CaptionHeight = TitleBarHeight,
            CornerRadius = new CornerRadius(0),
            GlassFrameThickness = new Thickness(0, 0, 0, 1),
            NonClientFrameEdges = NonClientFrameEdges.None,
            ResizeBorderThickness = GetResizeBorderThickness(resizeMode, windowState),
            UseAeroCaptionButtons = false
        };

    public static Thickness GetResizeBorderThickness(ResizeMode resizeMode, WindowState windowState)
    {
        if (windowState == WindowState.Maximized)
        {
            return new Thickness(0);
        }

        return resizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip
            ? new Thickness(ResizableBorderThickness)
            : new Thickness(0);
    }

    public static bool CanMinimize(ResizeMode resizeMode) =>
        resizeMode != ResizeMode.NoResize;

    public static bool CanMaximize(ResizeMode resizeMode, WindowState windowState) =>
        (resizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip) &&
        windowState != WindowState.Maximized;

    public static bool CanRestore(ResizeMode resizeMode, WindowState windowState) =>
        (resizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip) &&
        windowState == WindowState.Maximized;

    internal static NativeMinMaxInfo ComputeMinMaxInfo(
        NativeRect monitorBounds,
        NativeRect workAreaBounds,
        double minWidthDip,
        double minHeightDip,
        double maxWidthDip,
        double maxHeightDip,
        double dpiScaleX,
        double dpiScaleY,
        NativeMinMaxInfo current)
    {
        int workWidth = workAreaBounds.Right - workAreaBounds.Left;
        int workHeight = workAreaBounds.Bottom - workAreaBounds.Top;
        if (workWidth <= 0 || workHeight <= 0)
        {
            return current;
        }

        current.MaxPosition.X = workAreaBounds.Left - monitorBounds.Left;
        current.MaxPosition.Y = workAreaBounds.Top - monitorBounds.Top;
        current.MaxSize.X = workWidth;
        current.MaxSize.Y = workHeight;

        double scaleX = IsValidPositiveScale(dpiScaleX) ? dpiScaleX : 1.0;
        double scaleY = IsValidPositiveScale(dpiScaleY) ? dpiScaleY : 1.0;

        if (IsValidPositiveFinite(minWidthDip))
        {
            current.MinTrackSize.X = Math.Max(current.MinTrackSize.X, (int)Math.Ceiling(minWidthDip * scaleX));
        }

        if (IsValidPositiveFinite(minHeightDip))
        {
            current.MinTrackSize.Y = Math.Max(current.MinTrackSize.Y, (int)Math.Ceiling(minHeightDip * scaleY));
        }

        if (IsValidPositiveFinite(maxWidthDip))
        {
            current.MaxTrackSize.X = Math.Max(current.MinTrackSize.X, (int)Math.Floor(maxWidthDip * scaleX));
        }

        if (IsValidPositiveFinite(maxHeightDip))
        {
            current.MaxTrackSize.Y = Math.Max(current.MinTrackSize.Y, (int)Math.Floor(maxHeightDip * scaleY));
        }

        return current;
    }

    private static bool IsValidPositiveScale(double value) =>
        value > 0 && !double.IsNaN(value) && !double.IsInfinity(value);

    private static bool IsValidPositiveFinite(double value) =>
        value > 0 && !double.IsNaN(value) && !double.IsInfinity(value);

    private static void OnEnableCustomChromeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Window window)
        {
            return;
        }

        if (window.GetValue(ControllerProperty) is WindowChromeController existing)
        {
            existing.Detach();
            window.ClearValue(ControllerProperty);
        }

        if (e.NewValue is true)
        {
            var controller = new WindowChromeController(window);
            window.SetValue(ControllerProperty, controller);
            controller.Attach();
        }
    }

    private static bool TryApplyMinMaxInfo(Window window, IntPtr hwnd, IntPtr lParam)
    {
        if (window.ResizeMode == ResizeMode.NoResize)
        {
            return false;
        }

        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return false;
        }

        var monitorInfo = new NativeMonitorInfo
        {
            Size = Marshal.SizeOf(typeof(NativeMonitorInfo))
        };

        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            return false;
        }

        double dpiScaleX = 1.0;
        double dpiScaleY = 1.0;
        if (PresentationSource.FromVisual(window) is { CompositionTarget: { } target })
        {
            Matrix transformToDevice = target.TransformToDevice;
            dpiScaleX = transformToDevice.M11;
            dpiScaleY = transformToDevice.M22;
        }

        NativeMinMaxInfo current = Marshal.PtrToStructure<NativeMinMaxInfo>(lParam);
        NativeMinMaxInfo updated = ComputeMinMaxInfo(
            monitorInfo.Monitor,
            monitorInfo.Work,
            window.MinWidth,
            window.MinHeight,
            window.MaxWidth,
            window.MaxHeight,
            dpiScaleX,
            dpiScaleY,
            current);

        Marshal.StructureToPtr(updated, lParam, fDeleteOld: false);
        return true;
    }

    private static void ShowSystemMenu(Window window)
    {
        Point screenLocationInDips;
        if (window.Template?.FindName("PART_SystemMenuButton", window) is FrameworkElement anchor &&
            PresentationSource.FromVisual(anchor) is { CompositionTarget: { } target })
        {
            Point physicalPoint = anchor.PointToScreen(new Point(0, anchor.ActualHeight));
            screenLocationInDips = target.TransformFromDevice.Transform(physicalPoint);
        }
        else
        {
            screenLocationInDips = new Point(window.Left, window.Top + TitleBarHeight);
        }

        SystemCommands.ShowSystemMenu(window, screenLocationInDips);
    }

    private sealed class WindowChromeController
    {
        private readonly Window _window;
        private readonly WindowChrome _chrome;
        private readonly List<CommandBinding> _commandBindings = new();
        private DependencyPropertyDescriptor? _resizeModeDescriptor;
        private DependencyPropertyDescriptor? _windowStateDescriptor;
        private HwndSource? _hwndSource;
        private bool _detached;

        public WindowChromeController(Window window)
        {
            _window = window;
            _chrome = CreateWindowChrome(window.ResizeMode, window.WindowState);
        }

        public void Attach()
        {
            WindowChrome.SetWindowChrome(_window, _chrome);

            RegisterCommandBinding(
                SystemCommands.MinimizeWindowCommand,
                (_, e) => e.CanExecute = CanMinimize(_window.ResizeMode),
                (_, _) => SystemCommands.MinimizeWindow(_window));

            RegisterCommandBinding(
                SystemCommands.MaximizeWindowCommand,
                (_, e) => e.CanExecute = CanMaximize(_window.ResizeMode, _window.WindowState),
                (_, _) => SystemCommands.MaximizeWindow(_window));

            RegisterCommandBinding(
                SystemCommands.RestoreWindowCommand,
                (_, e) => e.CanExecute = CanRestore(_window.ResizeMode, _window.WindowState),
                (_, _) => SystemCommands.RestoreWindow(_window));

            RegisterCommandBinding(
                SystemCommands.CloseWindowCommand,
                (_, e) => e.CanExecute = true,
                (_, _) => SystemCommands.CloseWindow(_window));

            RegisterCommandBinding(
                SystemCommands.ShowSystemMenuCommand,
                (_, e) => e.CanExecute = true,
                (_, _) => ShowSystemMenu(_window));

            _window.SourceInitialized += OnSourceInitialized;
            _window.Closed += OnClosed;

            _resizeModeDescriptor = DependencyPropertyDescriptor.FromProperty(Window.ResizeModeProperty, typeof(Window));
            _resizeModeDescriptor?.AddValueChanged(_window, OnResizeModeChanged);

            _windowStateDescriptor = DependencyPropertyDescriptor.FromProperty(Window.WindowStateProperty, typeof(Window));
            _windowStateDescriptor?.AddValueChanged(_window, OnStateChanged);

            if (PresentationSource.FromVisual(_window) is HwndSource existingSource)
            {
                AttachHwndHook(existingSource);
            }
        }

        public void Detach()
        {
            if (_detached)
            {
                return;
            }

            _detached = true;
            DetachHwndHook();

            _window.SourceInitialized -= OnSourceInitialized;
            _window.Closed -= OnClosed;

            if (_resizeModeDescriptor is not null)
            {
                _resizeModeDescriptor.RemoveValueChanged(_window, OnResizeModeChanged);
                _resizeModeDescriptor = null;
            }

            if (_windowStateDescriptor is not null)
            {
                _windowStateDescriptor.RemoveValueChanged(_window, OnStateChanged);
                _windowStateDescriptor = null;
            }

            for (int i = 0; i < _commandBindings.Count; i++)
            {
                _window.CommandBindings.Remove(_commandBindings[i]);
            }

            _commandBindings.Clear();
        }

        private void RegisterCommandBinding(
            ICommand command,
            CanExecuteRoutedEventHandler canExecute,
            ExecutedRoutedEventHandler executed)
        {
            var binding = new CommandBinding(command, executed, canExecute);
            _commandBindings.Add(binding);
            _window.CommandBindings.Add(binding);
        }

        private void OnStateChanged(object? sender, EventArgs e)
        {
            SyncChromeMetrics();
            CommandManager.InvalidateRequerySuggested();
        }

        private void OnResizeModeChanged(object? sender, EventArgs e)
        {
            SyncChromeMetrics();
            CommandManager.InvalidateRequerySuggested();
        }

        private void SyncChromeMetrics()
        {
            Thickness targetBorder = GetResizeBorderThickness(_window.ResizeMode, _window.WindowState);
            if (_chrome.ResizeBorderThickness != targetBorder)
            {
                _chrome.ResizeBorderThickness = targetBorder;
            }
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            if (PresentationSource.FromVisual(_window) is HwndSource source)
            {
                AttachHwndHook(source);
            }
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            Detach();
            _window.ClearValue(ControllerProperty);
        }

        private void AttachHwndHook(HwndSource source)
        {
            if (ReferenceEquals(_hwndSource, source))
            {
                return;
            }

            DetachHwndHook();
            _hwndSource = source;
            _hwndSource.AddHook(WindowProc);
        }

        private void DetachHwndHook()
        {
            if (_hwndSource is not null)
            {
                _hwndSource.RemoveHook(WindowProc);
                _hwndSource = null;
            }
        }

        private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmGetMinMaxInfo && lParam != IntPtr.Zero && TryApplyMinMaxInfo(_window, hwnd, lParam))
            {
                handled = true;
            }

            return IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeMinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct NativeMonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public int Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref NativeMonitorInfo lpmi);
}
