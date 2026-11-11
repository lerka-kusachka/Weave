using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Weave.Services;

/// Единый вид заголовка у всех окон приложения: убирает стандартный значок (сине-зелёный квадратик слева)
/// и красит заголовок в цвет интерфейса (кремовый фон, коричневый текст).
/// Окрашивание работает в Windows 11; в Windows 10 заголовок останется стандартным, но уже без значка.
public static class WindowStyler
{
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_DLGMODALFRAME = 0x0001;
    private const uint WM_SETICON = 0x0080;
    private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004,
                       SWP_NOACTIVATE = 0x0010, SWP_FRAMECHANGED = 0x0020;

    // Цвета в формате COLORREF: 0x00BBGGRR
    private const int Cream = 0x00EAF2F7;   // #F7F2EA
    private const int Brown = 0x00344352;   // #524334
    private const int Line = 0x00D5DFE6;    // #E6DFD5

    /// Подключает оформление ко всем окнам приложения. Вызывается один раз при запуске.
    public static void Register() =>
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded));

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Window window) Apply(window);
    }

    public static void Apply(Window window)
    {
        // У главного окна собственная рамка WindowChrome: не меняем её Win32-стили.
        if (window.WindowStyle == WindowStyle.None) return;
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            // Убираем значок в заголовке
            SendMessage(hwnd, WM_SETICON, (IntPtr)1, IntPtr.Zero);
            SendMessage(hwnd, WM_SETICON, IntPtr.Zero, IntPtr.Zero);
            SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_DLGMODALFRAME);
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);

            // Цвета заголовка (Windows 11)
            SetDwm(hwnd, DWMWA_CAPTION_COLOR, Cream);
            SetDwm(hwnd, DWMWA_TEXT_COLOR, Brown);
            SetDwm(hwnd, DWMWA_BORDER_COLOR, Line);
        }
        catch (Exception)
        {
            // Оформление не критично: при любой проблеме окно просто остаётся стандартным
        }
    }

    private static void SetDwm(IntPtr hwnd, int attribute, int value) =>
        DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
