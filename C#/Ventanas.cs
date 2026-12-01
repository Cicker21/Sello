using System;
using System.IO;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace Sello
{
    internal static class Ventanas
    {
        /// Ruta del logotipo que se muestra en la barra de título y en la barra de tareas.
        private static readonly string RutaLogo = Path.Combine(AppContext.BaseDirectory, "Assets", "Sello.ico");

        /// Prepara una ventana de Sello: le pone el logotipo, fija su tamaño
        /// y si se puede redimensionar. Todas las ventanas deben llamarlo.
        public static void Dimensionar(Window ventana, int ancho, int alto, bool redimensionable)
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(ventana);
            var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
            var appWindow = AppWindow.GetFromWindowId(windowId);

            if (File.Exists(RutaLogo))
                appWindow.SetIcon(RutaLogo);

            appWindow.Resize(new Windows.Graphics.SizeInt32(ancho, alto));

            if (appWindow.Presenter is OverlappedPresenter presenter)
                presenter.IsResizable = redimensionable;
        }
    }
}
