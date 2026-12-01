using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Threading;
using System.Threading.Tasks;

namespace Sello
{
    /// Lee la URL de la ventana de navegador más reciente (Chrome, Edge, Firefox, Brave, Opera, Vivaldi…)
    /// con UI Automation: la barra de direcciones es el primer cuadro de texto de la ventana.
    /// Interop COM generado en compilación (compatible con el trimming de Release).
    internal static partial class NavegadorUrl
    {
        private static readonly HashSet<string> Navegadores = new(StringComparer.OrdinalIgnoreCase)
        {
            "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "chromium", "librewolf", "waterfox", "arc"
        };

        /// URL sin parámetros GET ni ancla, o null si no hay navegador abierto o no se puede leer.
        public static Task<string?> LeerAsync() => Task.Run(() =>
        {
            string? resultado = null;
            var hilo = new Thread(() =>
            {
                try { resultado = Leer(); }
                catch (Exception) { resultado = null; }
            }) { IsBackground = true };
            hilo.Start();
            return hilo.Join(TimeSpan.FromSeconds(3)) ? resultado : null;
        });

        /// Quita "?…" y "#…" y comprueba que sea una dirección web.
        public static string? Limpiar(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            url = url.Trim();
            if (url.Contains(' ')) return null; // texto de búsqueda, no una URL
            int corte = url.IndexOfAny(new[] { '?', '#' });
            if (corte >= 0) url = url[..corte];
            return ImportadorCsv.EsDireccionWeb(url) ? url : null;
        }

        private static string? Leer()
        {
            CoInitializeEx(0, 0 /* COINIT_MULTITHREADED */);

            nint ventana = VentanaNavegador();
            if (ventana == 0) return null;

            Guid clsid = new("ff48dba4-60ef-4201-aa87-54103eef594e"); // CUIAutomation
            Guid iid = typeof(IUIAutomation).GUID;
            if (CoCreateInstance(in clsid, 0, 1 /* CLSCTX_INPROC_SERVER */, in iid, out nint pUia) < 0 || pUia == 0)
                return null;

            var cw = new StrategyBasedComWrappers();
            var uia = (IUIAutomation)cw.GetOrCreateObjectForComInstance(pUia, CreateObjectFlags.None);
            Marshal.Release(pUia);

            uia.ElementFromHandle(ventana, out var raiz);
            if (raiz is null) return null;

            const int ControlTypeProperty = 30003, EditControlType = 50004, ValuePattern = 10002, Descendientes = 4;
            uia.CreatePropertyCondition(ControlTypeProperty, Variante.Entero(EditControlType), out var condicion);
            if (condicion is null) return null;

            raiz.FindFirst(Descendientes, condicion, out var cuadro);
            if (cuadro is null) return null;

            cuadro.GetCurrentPattern(ValuePattern, out nint pPatron);
            if (pPatron == 0) return null;
            var patron = (IUIAutomationValuePattern)cw.GetOrCreateObjectForComInstance(pPatron, CreateObjectFlags.None);
            Marshal.Release(pPatron);

            patron.GetCurrentValue(out string? valor);
            return Limpiar(valor);
        }

        /// Primera ventana de navegador visible en el orden de apilamiento (la usada más recientemente).
        private static nint VentanaNavegador()
        {
            var nombres = new Dictionary<uint, bool>();
            nint h = GetTopWindow(0);
            for (int n = 0; h != 0 && n < 5000; n++, h = GetWindow(h, 2 /* GW_HWNDNEXT */))
            {
                if (!IsWindowVisible(h) || GetWindowTextLengthW(h) == 0) continue;
                GetWindowThreadProcessId(h, out uint pid);
                if (!nombres.TryGetValue(pid, out bool esNavegador))
                {
                    try { esNavegador = Navegadores.Contains(Process.GetProcessById((int)pid).ProcessName); }
                    catch (Exception) { esNavegador = false; }
                    nombres[pid] = esNavegador;
                }
                if (esNavegador) return h;
            }
            return 0;
        }

        // ───────────────────────── Win32 / COM ─────────────────────────

        [LibraryImport("user32.dll")] private static partial nint GetTopWindow(nint hWnd);
        [LibraryImport("user32.dll")] private static partial nint GetWindow(nint hWnd, uint cmd);
        [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint hWnd);
        [LibraryImport("user32.dll")] private static partial int GetWindowTextLengthW(nint hWnd);
        [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint hWnd, out uint pid);
        [LibraryImport("ole32.dll")] private static partial int CoInitializeEx(nint reservado, uint modo);
        [LibraryImport("ole32.dll")] private static partial int CoCreateInstance(in Guid clsid, nint externo, uint contexto, in Guid iid, out nint objeto);

        /// VARIANT (16 bytes en x86, 24 en x64/ARM64): tipo + datos.
        [StructLayout(LayoutKind.Sequential)]
        internal struct Variante
        {
            public ushort Tipo;
            public ushort R1, R2, R3;
            public nint Dato;
            public nint Dato2;

            public static Variante Entero(int valor) => new() { Tipo = 3 /* VT_I4 */, Dato = valor };
        }

        // Solo se declaran los métodos usados; el resto ocupa su hueco en la tabla virtual con un marcador.

        [GeneratedComInterface]
        [Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee")]
        internal partial interface IUIAutomation
        {
            void CompareElements();
            void CompareRuntimeIds();
            void GetRootElement();
            void ElementFromHandle(nint hwnd, out IUIAutomationElement? elemento);
            void ElementFromPoint();
            void GetFocusedElement();
            void GetRootElementBuildCache();
            void ElementFromHandleBuildCache();
            void ElementFromPointBuildCache();
            void GetFocusedElementBuildCache();
            void CreateTreeWalker();
            void GetControlViewWalker();
            void GetContentViewWalker();
            void GetRawViewWalker();
            void GetRawViewCondition();
            void GetControlViewCondition();
            void GetContentViewCondition();
            void CreateCacheRequest();
            void CreateTrueCondition();
            void CreateFalseCondition();
            void CreatePropertyCondition(int propiedad, Variante valor, out IUIAutomationCondition? condicion);
        }

        [GeneratedComInterface]
        [Guid("352ffba8-0973-437c-a61f-f64cafd81df9")]
        internal partial interface IUIAutomationCondition { }

        [GeneratedComInterface]
        [Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e")]
        internal partial interface IUIAutomationElement
        {
            void SetFocus();
            void GetRuntimeId();
            void FindFirst(int ambito, IUIAutomationCondition condicion, out IUIAutomationElement? encontrado);
            void FindAll();
            void FindFirstBuildCache();
            void FindAllBuildCache();
            void BuildUpdatedCache();
            void GetCurrentPropertyValue();
            void GetCurrentPropertyValueEx();
            void GetCachedPropertyValue();
            void GetCachedPropertyValueEx();
            void GetCurrentPatternAs();
            void GetCachedPatternAs();
            void GetCurrentPattern(int patron, out nint objeto);
        }

        [GeneratedComInterface]
        [Guid("a94cd8b1-0844-4cd6-9d2d-640537ab39e9")]
        internal partial interface IUIAutomationValuePattern
        {
            void SetValue([MarshalAs(UnmanagedType.BStr)] string valor);
            void GetCurrentValue([MarshalAs(UnmanagedType.BStr)] out string? valor);
        }
    }
}
