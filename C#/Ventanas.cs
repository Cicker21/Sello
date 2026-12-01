using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace Sello
{
    internal static class Ventanas
    {
        /// Fija el tamaño de la ventana y si se puede redimensionar.
        public static void Dimensionar(Window ventana, int ancho, int alto, bool redimensionable)
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(ventana);
            var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
            var appWindow = AppWindow.GetFromWindowId(windowId);

            appWindow.Resize(new Windows.Graphics.SizeInt32(ancho, alto));

            if (appWindow.Presenter is OverlappedPresenter presenter)
                presenter.IsResizable = redimensionable;
        }
    }
}
