using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Networking.Connectivity;
using Windows.System;

namespace Sello
{
    /// Ventana principal: barra lateral, páginas (entradas, generador, sincronización, ajustes) y servicios.
    public sealed partial class Main : Window
    {
        private const double AnchoPanel = 230;

        private enum Pagina { Entradas, Generador, Sincronizacion, Ajustes }

        private readonly BaseDatos _bd;
        private readonly MotorSync _motor;
        private Estructura? _ventanaEstructura;
        private Pagina _pagina = Pagina.Entradas;
        private bool _recargarPendiente;
        private bool _cerrada;

        // Estado de la tabla
        private List<Registro> _registros = new();
        private string _filtro = "";
        private int? _ordenColumna;
        private bool _ordenAscendente = true;
        private readonly HashSet<string> _reveladas = new(); // NombreSql de columnas ocultas que se muestran

        // Detección de doble clic derecho (WinUI no tiene ese evento)
        private object? _ultimoDerecho;
        private long _ultimoDerechoMs;

        // Bloqueo por inactividad y sincronización automática
        private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _temporizadorBloqueo;
        private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _temporizadorSync;
        private DateTime _ultimaActividad = DateTime.UtcNow;
        private bool _sincronizandoAuto;

        // Sincronización: confianza (se lee desde el hilo del servidor) y registro
        private volatile List<DispositivoConfiable> _dispositivosConfiables;
        private readonly List<string> _registroSync = new();

        [DllImport("user32.dll")]
        private static extern uint GetDoubleClickTime();

        /// Qué celda es: la entrada y el índice de columna.
        private sealed record InfoCelda(Registro Registro, int Columna);

        internal sealed record EstadoRedInfo(string? Ssid, string? MacRouter, IReadOnlyList<IPAddress> Ips, bool Confiable);

        // ── Lo que usan las páginas ──
        internal BaseDatos Bd => _bd;
        internal MotorSync Motor => _motor;
        internal Ajustes Ajustes => new(_bd);
        internal EstadoRedInfo EstadoRed { get; private set; } = new(null, null, Array.Empty<IPAddress>(), false);
        internal string? ErrorServidor { get; private set; }
        internal IReadOnlyList<string> RegistroSync => _registroSync;
        internal event Action? RegistroSyncCambiado;

        internal Main(BaseDatos bd)
        {
            _bd = bd;
            InitializeComponent();
            Ventanas.Dimensionar(this, 1150, 760, redimensionable: true);

            _dispositivosConfiables = bd.DispositivosConfiables();
            _motor = new MotorSync(bd) { EsConfiable = EsConfiable };
            _motor.Registro += linea => DispatcherQueue.TryEnqueue(() =>
            {
                _registroSync.Add(linea);
                if (_registroSync.Count > 200) _registroSync.RemoveAt(0);
                RegistroSyncCambiado?.Invoke();
            });
            _motor.DatosCambiados += () => DispatcherQueue.TryEnqueue(() =>
            {
                if (_pagina == Pagina.Entradas) Recargar(Seleccionado?.Id);
                else _recargarPendiente = true;
                Mensaje("Las entradas se han actualizado desde otro dispositivo.", InfoBarSeverity.Informational);
            });

            PaginaGenerador.Iniciar(this);
            PaginaSincronizacion.Iniciar(this);
            PaginaAjustes.Iniciar(this);

            Recargar();

            // Actividad del usuario para el bloqueo automático
            Raiz.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, _) => _ultimaActividad = DateTime.UtcNow), true);
            Raiz.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, _) => _ultimaActividad = DateTime.UtcNow), true);
            _temporizadorBloqueo = DispatcherQueue.CreateTimer();
            _temporizadorBloqueo.Interval = TimeSpan.FromSeconds(15);
            _temporizadorBloqueo.Tick += (_, _) => ComprobarBloqueo();
            _temporizadorBloqueo.Start();

            _temporizadorSync = DispatcherQueue.CreateTimer();
            _temporizadorSync.Tick += async (_, _) => await SincronizacionAutomaticaAsync();
            ReprogramarSincronizacion();

            NetworkInformation.NetworkStatusChanged += AlCambiarRed;
            _ = ActualizarRedAsync();

            // Al cerrar: se paran servicios y ventanas que usan esta conexión, se cierra y se borra la clave de memoria
            Closed += (_, _) =>
            {
                _cerrada = true;
                NetworkInformation.NetworkStatusChanged -= AlCambiarRed;
                _temporizadorBloqueo.Stop();
                _temporizadorSync.Stop();
                _ventanaEstructura?.Close();
                _motor.Dispose();
                _bd.Dispose();
                MemoriaContraseña.Olvidar();
            };
        }

        // ───────────────────────── Navegación ─────────────────────────

        private void MostrarPagina(Pagina pagina)
        {
            _pagina = pagina;
            PaginaEntradas.Visibility = pagina == Pagina.Entradas ? Visibility.Visible : Visibility.Collapsed;
            PaginaGenerador.Visibility = pagina == Pagina.Generador ? Visibility.Visible : Visibility.Collapsed;
            PaginaSincronizacion.Visibility = pagina == Pagina.Sincronizacion ? Visibility.Visible : Visibility.Collapsed;
            PaginaAjustes.Visibility = pagina == Pagina.Ajustes ? Visibility.Visible : Visibility.Collapsed;

            bool entradas = pagina == Pagina.Entradas;
            BuscadorASB.Visibility = entradas ? Visibility.Visible : Visibility.Collapsed;
            ContadorT.Visibility = entradas ? Visibility.Visible : Visibility.Collapsed;
            TituloT.Text = pagina switch
            {
                Pagina.Generador => "Generador de contraseñas",
                Pagina.Sincronizacion => "Sincronización",
                Pagina.Ajustes => "Ajustes",
                _ => "Entradas"
            };

            switch (pagina)
            {
                case Pagina.Entradas when _recargarPendiente:
                    _recargarPendiente = false;
                    Recargar();
                    break;
                case Pagina.Generador: PaginaGenerador.AlMostrar(); break;
                case Pagina.Sincronizacion: PaginaSincronizacion.AlMostrar(); break;
                case Pagina.Ajustes: PaginaAjustes.AlMostrar(); break;
            }
        }

        private void VerEntradas_Click(object sender, RoutedEventArgs e) => MostrarPagina(Pagina.Entradas);
        private void Generador_Click(object sender, RoutedEventArgs e) => MostrarPagina(Pagina.Generador);
        private void Sincronizacion_Click(object sender, RoutedEventArgs e) => MostrarPagina(Pagina.Sincronizacion);
        private void Ajustes_Click(object sender, RoutedEventArgs e) => MostrarPagina(Pagina.Ajustes);

        // ───────────────────────── Panel lateral ─────────────────────────

        private void OcultarPanel_Click(object sender, RoutedEventArgs e) => MostrarPanel(false);
        private void MostrarPanel_Click(object sender, RoutedEventArgs e) => MostrarPanel(true);

        /// La flecha "ocultar" vive dentro del panel; cuando el panel no se ve, la flecha "mostrar" aparece fuera.
        private void MostrarPanel(bool visible)
        {
            ColumnaMenu.Width = new GridLength(visible ? AnchoPanel : 0);
            BarraLateral.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            MostrarPanelBtn.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        }

        // ───────────────────────── Bloqueo ─────────────────────────

        private void Bloquear_Click(object sender, RoutedEventArgs e) => Bloquear();

        private void ComprobarBloqueo()
        {
            int minutos = Ajustes.MinutosBloqueo;
            if (minutos > 0 && DateTime.UtcNow - _ultimaActividad > TimeSpan.FromMinutes(minutos)) Bloquear();
        }

        /// Cierra la bóveda (se borra la clave de memoria) y vuelve a pedir la contraseña.
        private void Bloquear()
        {
            if (_cerrada) return;
            new Inicio().Activate();
            Close();
        }

        // ───────────────────────── Tabla ─────────────────────────

        private static double Ancho(TipoColumna tipo) => tipo switch
        {
            TipoColumna.Id => 70,
            TipoColumna.SiNo => 80,
            TipoColumna.Numero => 110,
            TipoColumna.Fecha => 120,
            TipoColumna.Telefono => 150,
            TipoColumna.Contraseña => 150,
            TipoColumna.Email or TipoColumna.Url => 220,
            TipoColumna.TextoLargo => 280,
            _ => 180
        };

        /// Lee de nuevo las entradas de la base de datos y repinta.
        private void Recargar(long? seleccionar = null)
        {
            _registros = _bd.LeerRegistros();
            var nombres = _bd.Columnas.Select(c => c.NombreSql).ToHashSet();
            _reveladas.RemoveWhere(n => !nombres.Contains(n));
            if (_ordenColumna >= _bd.Columnas.Count) _ordenColumna = null;
            Pintar(seleccionar);
        }

        private bool Revelada(DefinicionColumna col) => _reveladas.Contains(col.NombreSql);

        /// Texto que se ve en una celda (enmascarado si la columna oculta datos y no está revelada).
        private string TextoVisible(DefinicionColumna col, object? valor)
        {
            string texto = ImportadorCsv.Mostrar(col.Tipo, valor);
            return col.Oculta && !Revelada(col) && texto.Length > 0 ? Previsualizacion.Oculto : texto;
        }

        /// Pinta cabecera y filas aplicando búsqueda, orden y columnas reveladas.
        private void Pintar(long? seleccionar = null)
        {
            var cols = _bd.Columnas;

            // Cabecera
            CabeceraTabla.Children.Clear();
            CabeceraTabla.ColumnDefinitions.Clear();
            for (int c = 0; c < cols.Count; c++)
            {
                var col = cols[c];
                string sufijo = (_ordenColumna == c ? (_ordenAscendente ? "  ▲" : "  ▼") : "")
                              + (col.Oculta && Revelada(col) ? "  👁" : "");
                var celda = Previsualizacion.CeldaCabecera(col, sufijo);
                celda.Tag = c;
                ToolTipService.SetToolTip(celda,
                    (col.Oculta ? "Doble clic izquierdo: mostrar u ocultar los datos\n" : "") +
                    "Doble clic derecho: ordenar ascendente / descendente");
                celda.DoubleTapped += Cabecera_DoubleTapped;
                celda.RightTapped += Cabecera_RightTapped;

                CabeceraTabla.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Ancho(col.Tipo)) });
                Previsualizacion.Colocar(CabeceraTabla, celda, 0, c);
            }

            // Filas
            var visibles = Ordenar(_registros.Where(Coincide).ToList());
            TablaLV.Items.Clear();
            foreach (var r in visibles)
            {
                var fila = new Grid { ColumnSpacing = 1, Tag = r };
                for (int c = 0; c < cols.Count; c++)
                {
                    fila.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Ancho(cols[c].Tipo)) });
                    var celda = new Border
                    {
                        Background = Previsualizacion.Pincel(0, 0, 0, 0), // transparente pero recibe clics
                        Tag = new InfoCelda(r, c),
                        Child = TextoCelda(cols[c], r.Valores[c])
                    };
                    celda.DoubleTapped += Celda_DoubleTapped;
                    celda.RightTapped += Celda_RightTapped;
                    Previsualizacion.Colocar(fila, celda, 0, c);
                }
                TablaLV.Items.Add(fila);

                if (seleccionar == r.Id)
                {
                    TablaLV.SelectedItem = fila;
                    TablaLV.ScrollIntoView(fila);
                }
            }

            // Contador y estado vacío
            int total = _registros.Count;
            ContadorT.Text = _filtro.Length > 0
                ? $"{visibles.Count} de {total} entradas"
                : total == 1 ? "1 entrada" : $"{total} entradas";

            if (total == 0) VacioT.Text = "No hay entradas. Pulsa «Añadir» para crear la primera.";
            else if (visibles.Count == 0) VacioT.Text = $"Ninguna entrada contiene «{_filtro}».";
            VacioT.Visibility = visibles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private TextBlock TextoCelda(DefinicionColumna col, object? valor)
        {
            string real = ImportadorCsv.Mostrar(col.Tipo, valor);
            string visible = TextoVisible(col, valor);
            var tb = new TextBlock
            {
                Text = visible.Replace("\r", "").Replace('\n', ' '),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 6, 10, 6)
            };
            if (visible == real && real.Length > 0) ToolTipService.SetToolTip(tb, real);
            return tb;
        }

        private Registro? Seleccionado => (TablaLV.SelectedItem as FrameworkElement)?.Tag as Registro;

        // ───────────────────────── Buscador ─────────────────────────

        private void Buscador_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            _filtro = sender.Text.Trim();
            Pintar();
        }

        /// Búsqueda sin distinguir mayúsculas: ambos lados se pasan a minúsculas ("xx" está en "XxZZ").
        /// Las columnas ocultas solo se buscan si están reveladas, para no deducir su contenido.
        private bool Coincide(Registro r)
        {
            if (_filtro.Length == 0) return true;
            var cultura = CultureInfo.CurrentCulture;
            string buscado = _filtro.ToLower(cultura);

            var cols = _bd.Columnas;
            for (int c = 0; c < cols.Count; c++)
            {
                if (cols[c].Oculta && !Revelada(cols[c])) continue;
                if (ImportadorCsv.Mostrar(cols[c].Tipo, r.Valores[c]).ToLower(cultura).Contains(buscado))
                    return true;
            }
            return false;
        }

        // ───────────────────────── Ordenar y revelar (cabecera) ─────────────────────────

        private List<Registro> Ordenar(List<Registro> lista)
        {
            if (_ordenColumna is not int c) return lista;
            int signo = _ordenAscendente ? 1 : -1;
            lista.Sort((x, y) =>
            {
                object? a = x.Valores[c], b = y.Valores[c];
                if (a is null && b is null) return x.Id.CompareTo(y.Id);
                if (a is null) return 1;   // vacíos siempre al final
                if (b is null) return -1;
                int r = CompararValores(a, b) * signo;
                return r != 0 ? r : x.Id.CompareTo(y.Id);
            });
            return lista;
        }

        private static int CompararValores(object a, object b) => (a, b) switch
        {
            (double x, double y) => x.CompareTo(y),
            (long x, long y) => x.CompareTo(y),
            _ => string.Compare(Convert.ToString(a, CultureInfo.CurrentCulture),
                                Convert.ToString(b, CultureInfo.CurrentCulture),
                                CultureInfo.CurrentCulture, CompareOptions.IgnoreCase)
        };

        /// Doble clic izquierdo en la cabecera: muestra u oculta los datos de una columna oculta.
        private void Cabecera_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: int c }) return;
            e.Handled = true;
            var col = _bd.Columnas[c];
            if (!col.Oculta)
            {
                Mensaje($"La columna «{col.Nombre}» no oculta datos.", InfoBarSeverity.Informational);
                return;
            }
            if (!_reveladas.Remove(col.NombreSql)) _reveladas.Add(col.NombreSql);
            Pintar(Seleccionado?.Id);
        }

        /// Doble clic derecho en la cabecera: ordena por esa columna (ascendente ↔ descendente).
        private void Cabecera_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: int c }) return;
            e.Handled = true;
            if (!EsDobleDerecho(("cabecera", c))) return;

            if (_ordenColumna == c) _ordenAscendente = !_ordenAscendente;
            else
            {
                _ordenColumna = c;
                _ordenAscendente = true;
            }
            Pintar(Seleccionado?.Id);
        }

        private bool EsDobleDerecho(object objetivo)
        {
            long ahora = Environment.TickCount64;
            bool doble = Equals(_ultimoDerecho, objetivo) && ahora - _ultimoDerechoMs <= GetDoubleClickTime();
            _ultimoDerecho = doble ? null : objetivo;
            _ultimoDerechoMs = ahora;
            return doble;
        }

        // ───────────────────────── Copiar y editar (celdas) ─────────────────────────

        /// Doble clic izquierdo en una celda: copia su contenido real al portapapeles.
        private void Celda_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (sender is not Border { Tag: InfoCelda info, Child: TextBlock }) return; // no mientras se edita
            e.Handled = true;

            var col = _bd.Columnas[info.Columna];
            string texto = ImportadorCsv.Mostrar(col.Tipo, info.Registro.Valores[info.Columna]);
            if (texto.Length == 0)
            {
                Mensaje("La celda está vacía; no hay nada que copiar.", InfoBarSeverity.Informational);
                return;
            }

            bool sensible = col.Cifrada || col.Oculta || col.Tipo == TipoColumna.Contraseña;
            int segundos = Ajustes.SegundosPortapapeles;
            if (!Portapapeles.Copiar(texto, sensible, segundos))
            {
                Mensaje("No se pudo acceder al portapapeles.", InfoBarSeverity.Error);
                return;
            }
            Mensaje(sensible && segundos > 0
                ? $"«{col.Nombre}» copiado. Se borrará del portapapeles en {segundos} s."
                : $"«{col.Nombre}» copiado al portapapeles.", InfoBarSeverity.Success);
        }

        /// Doble clic derecho en una celda: se edita en la propia celda.
        private void Celda_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            if (sender is not Border { Tag: InfoCelda info, Child: TextBlock } celda) return;
            e.Handled = true;
            if (!EsDobleDerecho(info)) return;
            EditarCelda(celda, info);
        }

        /// Cambia la celda por un editor. Enter (Ctrl+Enter en texto largo) o salir de la celda guarda; Esc cancela.
        private void EditarCelda(Border celda, InfoCelda info)
        {
            var col = _bd.Columnas[info.Columna];
            var r = info.Registro;
            if (col.EsId)
            {
                Mensaje("El ID no se puede editar.", InfoBarSeverity.Informational);
                return;
            }

            object? valorActual = r.Valores[info.Columna];
            Control editor;
            Func<string?> leer;

            if (col.Tipo == TipoColumna.SiNo)
            {
                var cb = new CheckBox { IsChecked = valorActual is long l && l != 0, MinWidth = 0, Margin = new Thickness(10, 0, 0, 0) };
                leer = () => cb.IsChecked == true ? "Sí" : "No";
                editor = cb;
            }
            else if (col.Tipo == TipoColumna.Contraseña || col.Oculta)
            {
                var pb = new PasswordBox { Password = ImportadorCsv.Mostrar(col.Tipo, valorActual), PasswordRevealMode = PasswordRevealMode.Peek };
                leer = () => pb.Password;
                editor = pb;
            }
            else if (ConSugerencias(col))
            {
                var asb = CuadroConSugerencias(col, ImportadorCsv.Mostrar(col.Tipo, valorActual), "");
                leer = () => asb.Text;
                editor = asb;
            }
            else
            {
                var tb = new TextBox
                {
                    Text = ImportadorCsv.Mostrar(col.Tipo, valorActual),
                    AcceptsReturn = col.Tipo == TipoColumna.TextoLargo,
                    TextWrapping = col.Tipo == TipoColumna.TextoLargo ? TextWrapping.Wrap : TextWrapping.NoWrap
                };
                leer = () => tb.Text;
                editor = tb;
            }
            string? original = leer();

            bool terminado = false;
            void Terminar(bool guardar, bool seguirSiError)
            {
                if (terminado) return;
                if (guardar && leer() != original)
                {
                    var errores = _bd.ActualizarCelda(r.Id, info.Columna, leer());
                    if (errores.Count > 0)
                    {
                        Mensaje(string.Join(" ", errores) + (seguirSiError ? "" : " Se ha restaurado el valor anterior."),
                                InfoBarSeverity.Error);
                        if (seguirSiError) return;
                    }
                    else
                    {
                        // Relee la entrada: también pueden haber cambiado las fechas "Auto"
                        if (_bd.LeerRegistro(r.Id) is Registro nuevo)
                            Array.Copy(nuevo.Valores, r.Valores, r.Valores.Length);
                        RefrescarFila(celda);
                        Mensaje($"«{col.Nombre}» actualizado.", InfoBarSeverity.Success);
                    }
                }
                terminado = true;
                celda.Child = TextoCelda(col, r.Valores[info.Columna]);
            }

            editor.PreviewKeyDown += (_, k) =>
            {
                bool ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
                if (k.Key == VirtualKey.Escape)
                {
                    k.Handled = true;
                    Terminar(guardar: false, seguirSiError: false);
                }
                else if (k.Key == VirtualKey.Enter && (col.Tipo != TipoColumna.TextoLargo || ctrl))
                {
                    k.Handled = true;
                    Terminar(guardar: true, seguirSiError: true);
                }
            };
            editor.LostFocus += (_, _) =>
            {
                // Con la lista de sugerencias abierta el foco puede irse a ella: aún se está editando
                if (editor is AutoSuggestBox { IsSuggestionListOpen: true }) return;
                Terminar(guardar: true, seguirSiError: false);
            };
            if (editor is CheckBox casilla) casilla.Click += (_, _) => Terminar(guardar: true, seguirSiError: false);
            // Elegir una sugerencia con el ratón (o Enter sobre ella) guarda directamente
            if (editor is AutoSuggestBox sugerencias)
                sugerencias.QuerySubmitted += (_, _) => Terminar(guardar: true, seguirSiError: true);

            editor.Loaded += (_, _) =>
            {
                editor.Focus(FocusState.Programmatic);
                if (editor is TextBox t) t.SelectAll();
            };
            celda.Child = editor;
            Mensaje(col.Tipo == TipoColumna.TextoLargo
                ? "Editando: Ctrl+Enter guarda, Esc cancela."
                : "Editando: Enter guarda, Esc cancela.", InfoBarSeverity.Informational);
        }

        /// Repinta las demás celdas de la fila de <paramref name="editada"/> (la editada la repinta su editor).
        private void RefrescarFila(Border editada)
        {
            if (editada.Parent is not Grid fila) return;
            foreach (var celda in fila.Children.OfType<Border>())
                if (celda != editada && celda.Tag is InfoCelda i && celda.Child is TextBlock)
                    celda.Child = TextoCelda(_bd.Columnas[i.Columna], i.Registro.Valores[i.Columna]);
        }

        // ───────────────────────── Añadir ─────────────────────────

        private async void Añadir_Click(object sender, RoutedEventArgs e)
        {
            MostrarPagina(Pagina.Entradas);
            var cols = _bd.Columnas;
            var ajustes = Ajustes;
            var lectores = new Func<string?>[cols.Count];

            long proximoId = _bd.ProximoId();
            string etiquetaId = cols.FirstOrDefault(c => c.EsId)?.Nombre ?? "Nº de entrada";

            // Autorrelleno: contraseña (última generada o portapapeles) y URL del navegador
            int iClave = Enumerable.Range(0, cols.Count).FirstOrDefault(i => cols[i].Tipo == TipoColumna.Contraseña, -1);
            int iUrl = ColumnaParaUrl(cols);
            string? clave = null, origenClave = null, url = null;
            if (iClave >= 0)
            {
                if (ajustes.UsarContraseñaGenerada && MemoriaContraseña.Obtener() is string generada)
                {
                    clave = generada;
                    origenClave = "Contraseña del generador.";
                }
                else if (ajustes.LeerPortapapeles && await Portapapeles.LeerTextoAsync() is string copiada
                         && Portapapeles.PareceContraseña(copiada))
                {
                    clave = copiada;
                    origenClave = "Contraseña tomada del portapapeles.";
                }
            }
            if (iUrl >= 0 && ajustes.LeerUrlNavegador)
                url = await NavegadorUrl.LeerAsync();

            // Paso 1: formulario
            var formulario = new StackPanel { Spacing = 12 };
            formulario.Children.Add(new TextBlock
            {
                Text = $"{etiquetaId}: {proximoId}  ·  se asigna automáticamente",
                Opacity = 0.7
            });
            var errorT = new TextBlock
            {
                Foreground = Previsualizacion.Pincel(0xFF, 0xFF, 0x8A, 0x80),
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };
            for (int i = 0; i < cols.Count; i++)
            {
                var col = cols[i];
                if (col.EsId) { lectores[i] = () => null; continue; }

                string? inicial = i == iClave ? clave : i == iUrl ? url : null;
                string? origen = i == iClave ? origenClave : i == iUrl && url is not null ? "URL del navegador, sin parámetros." : null;
                var (control, leer) = CrearEditor(col, inicial);
                lectores[i] = leer;

                var campo = new StackPanel { Spacing = 4 };
                campo.Children.Add(new TextBlock
                {
                    Text = col.Nombre + (col.Obligatoria ? " *" : "") + (col.Cifrada ? "  🔒" : "") +
                           (col.AutoFecha ? "  (si la dejas vacía, hoy)" : ""),
                    FontWeight = FontWeights.SemiBold
                });
                campo.Children.Add(control);
                if (origen is not null)
                    campo.Children.Add(new TextBlock { Text = origen, FontSize = 12, Opacity = 0.6 });
                formulario.Children.Add(campo);
            }
            formulario.Children.Add(new TextBlock { Text = "* obligatoria   🔒 se guarda cifrada", FontSize = 12, Opacity = 0.6 });
            formulario.Children.Add(errorT);
            var vistaFormulario = new ScrollViewer { Content = formulario, MaxHeight = 480, Padding = new Thickness(0, 0, 16, 0) };

            string tituloFormulario = $"Añadir entrada nº {proximoId}";
            string?[] brutos = Array.Empty<string?>();
            bool revisando = false;
            bool guardado = false;

            var dialogo = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = tituloFormulario,
                Content = vistaFormulario,
                PrimaryButtonText = "Revisar",
                CloseButtonText = "Cancelar",
                DefaultButton = ContentDialogButton.Primary
            };

            void VolverAlFormulario(IEnumerable<string>? errores)
            {
                revisando = false;
                dialogo.Title = tituloFormulario;
                dialogo.Content = vistaFormulario;
                dialogo.PrimaryButtonText = "Revisar";
                dialogo.SecondaryButtonText = "";
                if (errores is not null)
                {
                    errorT.Text = string.Join("\n", errores);
                    errorT.Visibility = Visibility.Visible;
                }
            }

            dialogo.PrimaryButtonClick += (_, a) =>
            {
                if (!revisando)
                {
                    // Paso 1 → 2: validar y mostrar el resumen para confirmar
                    a.Cancel = true;
                    brutos = lectores.Select(l => l()).ToArray();
                    var errores = _bd.ValidarEntrada(brutos);
                    if (errores.Count > 0)
                    {
                        VolverAlFormulario(errores);
                        return;
                    }
                    errorT.Visibility = Visibility.Collapsed;
                    revisando = true;
                    dialogo.Title = $"¿Añadir la entrada nº {proximoId}?";
                    dialogo.Content = Resumen(cols, brutos, etiquetaId, proximoId);
                    dialogo.PrimaryButtonText = "Confirmar";
                    dialogo.SecondaryButtonText = "Volver";
                    return;
                }

                // Paso 2: confirmar → guardar (aquí se detectan los duplicados en columnas únicas)
                var resultado = _bd.Insertar(brutos);
                if (resultado.Count > 0)
                {
                    a.Cancel = true;
                    VolverAlFormulario(resultado);
                    return;
                }
                guardado = true;
            };
            dialogo.SecondaryButtonClick += (_, a) =>
            {
                a.Cancel = true;
                VolverAlFormulario(null);
            };

            await dialogo.ShowAsync();

            if (guardado)
            {
                // La contraseña generada ya se ha usado: se olvida
                if (iClave >= 0 && clave is not null && brutos[iClave] == clave && origenClave == "Contraseña del generador.")
                    MemoriaContraseña.Olvidar();

                long? nuevo = _bd.LeerRegistros().LastOrDefault()?.Id;
                Recargar(nuevo);
                Mensaje($"Entrada nº {nuevo} añadida.", InfoBarSeverity.Success);
            }
        }

        private static readonly string[] NombresDeWeb = { "url", "web", "sitio", "página", "pagina", "enlace", "link", "dominio", "dirección", "direccion" };

        /// Dónde poner la URL del navegador: la primera columna de tipo URL; si no hay, la primera columna
        /// de texto cuyo nombre indique que es una web ("Web", "Sitio", "Página", "URL"…). -1 si ninguna.
        private static int ColumnaParaUrl(IReadOnlyList<DefinicionColumna> cols)
        {
            int i = Enumerable.Range(0, cols.Count).FirstOrDefault(i => cols[i].Tipo == TipoColumna.Url, -1);
            if (i >= 0) return i;
            return Enumerable.Range(0, cols.Count).FirstOrDefault(i =>
                cols[i].Tipo == TipoColumna.Texto &&
                NombresDeWeb.Any(n => cols[i].Nombre.Contains(n, StringComparison.CurrentCultureIgnoreCase)), -1);
        }

        // ───────────────────────── Sugerencias (emails, teléfonos y texto) ─────────────────────────

        private const int MaxSugerencias = 8;

        private static bool ConSugerencias(DefinicionColumna col) =>
            col.Tipo is TipoColumna.Email or TipoColumna.Telefono or TipoColumna.Texto && !col.Oculta;

        /// ¿Lo escrito parece el principio de un teléfono? (solo dígitos, espacios, +, -, paréntesis)
        private static bool PareceTelefono(string escrito) =>
            escrito.Any(char.IsDigit) && escrito.All(ch => char.IsDigit(ch) || ch is ' ' or '+' or '-' or '(' or ')');

        private static string SoloDigitos(string texto) => new(texto.Where(char.IsDigit).ToArray());

        /// ¿El teléfono empieza por lo escrito? Se comparan solo los dígitos, con y sin el prefijo de país
        /// ("600" encuentra "+34 600 000 000").
        private static bool TelefonoEmpiezaPor(string telefono, string digitos)
        {
            if (SoloDigitos(telefono).StartsWith(digitos, StringComparison.Ordinal)) return true;
            var t = telefono.Trim();
            if (!t.StartsWith('+')) return false;
            int espacio = t.IndexOfAny(new[] { ' ', '-', '(' });
            return espacio > 0 && SoloDigitos(t[espacio..]).StartsWith(digitos, StringComparison.Ordinal);
        }

        /// Valores ya guardados que empiezan por lo escrito (sin distinguir mayúsculas), los más usados primero.
        /// Emails y teléfonos: de todas las columnas de ese tipo. Texto: solo de la misma columna, y si lo escrito
        /// son números también encuentra teléfonos (columnas mixtas). Nunca salen de columnas ocultas.
        private List<string> Sugerencias(DefinicionColumna col, string escrito)
        {
            escrito = escrito.Trim();
            if (escrito.Length == 0) return new List<string>();

            var tipo = col.Tipo;
            var cultura = CultureInfo.CurrentCulture;
            string minusculas = escrito.ToLower(cultura);
            string digitos = SoloDigitos(escrito);
            bool comoTelefono = tipo == TipoColumna.Telefono || (tipo == TipoColumna.Texto && PareceTelefono(escrito));
            if (tipo == TipoColumna.Telefono && digitos.Length == 0) return new List<string>();

            var cols = _bd.Columnas;
            var indices = tipo == TipoColumna.Texto
                ? Enumerable.Range(0, cols.Count).Where(c => ReferenceEquals(cols[c], col)).ToList()
                : Enumerable.Range(0, cols.Count).Where(c => cols[c].Tipo == tipo && !cols[c].Oculta).ToList();

            return _registros
                .SelectMany(r => indices.Select(c => ImportadorCsv.Mostrar(tipo, r.Valores[c])))
                .Where(v => v.Length > 0 && (
                    (tipo != TipoColumna.Telefono && v.ToLower(cultura).StartsWith(minusculas, StringComparison.Ordinal)) ||
                    (comoTelefono && TelefonoEmpiezaPor(v, digitos))))
                .GroupBy(v => v, StringComparer.CurrentCultureIgnoreCase)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
                .Select(g => g.Key)
                .Where(v => !string.Equals(v, escrito, StringComparison.CurrentCultureIgnoreCase))
                .Take(MaxSugerencias)
                .ToList();
        }

        /// Cuadro de texto que va sugiriendo valores ya guardados mientras se escribe.
        private AutoSuggestBox CuadroConSugerencias(DefinicionColumna col, string texto, string placeholder)
        {
            var cuadro = new AutoSuggestBox { Text = texto, PlaceholderText = placeholder };
            cuadro.TextChanged += (s, a) =>
            {
                if (a.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                    s.ItemsSource = Sugerencias(col, s.Text);
            };
            cuadro.SuggestionChosen += (s, a) => s.Text = a.SelectedItem as string ?? s.Text;

            // Tab con sugerencias a la vista: completa con la marcada (flechas) o con la primera y sigue editando
            cuadro.PreviewKeyDown += (s, k) =>
            {
                if (k.Key != VirtualKey.Tab || !cuadro.IsSuggestionListOpen ||
                    cuadro.ItemsSource is not List<string> { Count: > 0 } lista)
                    return;

                k.Handled = true;
                string elegida = lista.FirstOrDefault(v => v == cuadro.Text) ?? lista[0];
                cuadro.Text = elegida;
                cuadro.IsSuggestionListOpen = false;
                if (TextoInterno(cuadro) is TextBox interno)
                {
                    interno.SelectionStart = interno.Text.Length; // cursor al final para seguir escribiendo
                    interno.SelectionLength = 0;
                }
            };
            return cuadro;
        }

        /// El TextBox que hay dentro de un AutoSuggestBox (para mover el cursor).
        private static TextBox? TextoInterno(DependencyObject elemento)
        {
            int n = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(elemento);
            for (int i = 0; i < n; i++)
            {
                var hijo = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(elemento, i);
                if (hijo is TextBox t) return t;
                if (TextoInterno(hijo) is TextBox encontrado) return encontrado;
            }
            return null;
        }

        private static string Placeholder(TipoColumna tipo) => tipo switch
        {
            TipoColumna.Email => "usuario@ejemplo.com",
            TipoColumna.Url => "https://ejemplo.com, ejemplo.com o 192.168.1.10",
            TipoColumna.Telefono => "+34 600 000 000",
            TipoColumna.Numero => "0",
            _ => ""
        };

        private (FrameworkElement control, Func<string?> leer) CrearEditor(DefinicionColumna col, string? inicial)
        {
            switch (col.Tipo)
            {
                case TipoColumna.TextoLargo:
                {
                    var tb = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 90, Text = inicial ?? "" };
                    return (tb, () => tb.Text);
                }
                case TipoColumna.Fecha:
                {
                    var cdp = new CalendarDatePicker { PlaceholderText = "Elige una fecha", HorizontalAlignment = HorizontalAlignment.Stretch };
                    return (cdp, () => cdp.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                }
                case TipoColumna.SiNo:
                {
                    var ts = new ToggleSwitch { OnContent = "Sí", OffContent = "No" };
                    return (ts, () => ts.IsOn ? "Sí" : "No");
                }
            }

            // Contraseñas y columnas ocultas: no se ven mientras se escriben
            if (col.Tipo == TipoColumna.Contraseña || col.Oculta)
            {
                var pb = new PasswordBox { PasswordRevealMode = PasswordRevealMode.Peek, Password = inicial ?? "" };
                return (pb, () => pb.Password);
            }

            if (ConSugerencias(col))
            {
                var sugerido = CuadroConSugerencias(col, inicial ?? "", Placeholder(col.Tipo));
                return (sugerido, () => sugerido.Text);
            }

            var caja = new TextBox { Text = inicial ?? "", PlaceholderText = Placeholder(col.Tipo) };
            return (caja, () => caja.Text);
        }

        private static FrameworkElement Resumen(IReadOnlyList<DefinicionColumna> cols, string?[] brutos,
                                                string etiquetaId, long proximoId)
        {
            var tabla = new Grid { ColumnSpacing = 16, RowSpacing = 8 };
            tabla.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            tabla.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            void Fila(int fila, string nombre, string valor)
            {
                tabla.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Previsualizacion.Colocar(tabla, new TextBlock { Text = nombre, Opacity = 0.7 }, fila, 0);
                Previsualizacion.Colocar(tabla, new TextBlock { Text = valor, TextWrapping = TextWrapping.Wrap }, fila, 1);
            }

            int n = 0;
            Fila(n++, etiquetaId, proximoId.ToString());
            for (int i = 0; i < cols.Count; i++)
            {
                var col = cols[i];
                if (col.EsId) continue;

                ImportadorCsv.TryNormalizar(col.Tipo, brutos[i], out var valor, out _);
                if (valor is null && col.AutoFecha) valor = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                string texto = ImportadorCsv.Mostrar(col.Tipo, valor);
                if (texto.Length == 0) texto = "—";
                else if (col.Oculta || col.Tipo == TipoColumna.Contraseña) texto = Previsualizacion.Oculto;
                Fila(n++, col.Nombre, texto);
            }
            return new ScrollViewer { Content = tabla, MaxHeight = 480 };
        }

        // ───────────────────────── Borrar ─────────────────────────

        private async void Borrar_Click(object sender, RoutedEventArgs e)
        {
            MostrarPagina(Pagina.Entradas);
            if (Seleccionado is not Registro r)
            {
                Mensaje("Selecciona una entrada en la tabla para borrarla.", InfoBarSeverity.Informational);
                return;
            }

            var cols = _bd.Columnas;
            var descripcion = string.Join(" · ", cols
                .Select((c, i) => (c, texto: ImportadorCsv.Mostrar(c.Tipo, r.Valores[i])))
                .Where(x => !x.c.EsId && !x.c.Oculta && x.c.Tipo != TipoColumna.Contraseña && x.texto.Length > 0)
                .Take(2)
                .Select(x => x.texto));

            var confirmar = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = "¿Borrar entrada?",
                Content = new TextBlock
                {
                    Text = $"Se borrará la entrada nº {r.Id}" + (descripcion.Length > 0 ? $" ({descripcion})" : "") +
                           ".\n\nEsta acción no se puede deshacer.",
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = "Borrar",
                CloseButtonText = "Cancelar",
                DefaultButton = ContentDialogButton.Close
            };
            if (await confirmar.ShowAsync() != ContentDialogResult.Primary) return;

            bool borrada = _bd.Borrar(r.Id);
            Recargar();
            Mensaje(borrada ? "Entrada borrada." : "No se encontró la entrada; puede que ya estuviera borrada.",
                    borrada ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        }

        // ───────────────────────── Modificar estructura ─────────────────────────

        private void Modificar_Click(object sender, RoutedEventArgs e)
        {
            if (_ventanaEstructura is not null)
            {
                _ventanaEstructura.Activate();
                return;
            }

            MostrarPagina(Pagina.Entradas);
            _ventanaEstructura = new Estructura(_bd, _motor, alAplicar: () =>
            {
                Recargar();
                Mensaje("Estructura modificada. Recuerda hacer el mismo cambio en los dispositivos con los que sincronizas.",
                        InfoBarSeverity.Success);
            });
            _ventanaEstructura.Closed += (_, _) =>
            {
                _ventanaEstructura = null;
                Ocupado(false);
            };
            Ocupado(true);
            _ventanaEstructura.Activate();
        }

        // ───────────────────────── Sincronización ─────────────────────────

        /// Lo llama el servidor de sincronización (en su hilo): ¿es esta IP un dispositivo de confianza?
        internal bool EsConfiable(IPAddress ip) =>
            Red.EsDispositivoConfiable(_dispositivosConfiables, ip, EstadoRed.Ssid ?? Red.SsidActual(), () => Red.Mac(ip));

        private void AlCambiarRed(object? sender) =>
            DispatcherQueue.TryEnqueue(async () => { if (!_cerrada) await ActualizarRedAsync(); });

        /// Relee la red y la confianza, y abre o cierra el puerto según corresponda.
        internal async Task ActualizarRedAsync()
        {
            if (_cerrada) return;
            var redes = _bd.RedesConfiables();
            _dispositivosConfiables = _bd.DispositivosConfiables();
            var (ssid, macRouter, ips) = await Task.Run(() => (Red.SsidActual(), Red.MacRouter(), Red.IpsLocales()));
            if (_cerrada) return;

            bool confiable = Red.EnRedConfiable(redes, ssid, macRouter);
            EstadoRed = new EstadoRedInfo(ssid, macRouter, ips, confiable);

            var ajustes = Ajustes;
            ErrorServidor = null;
            if (ajustes.SincronizacionActivada && _bd.ClaveSync is not null && confiable)
            {
                try
                {
                    _motor.Iniciar(ajustes.Puerto);
                }
                catch (SocketException ex)
                {
                    _motor.Detener();
                    ErrorServidor = $"No se pudo abrir el puerto {ajustes.Puerto}: {ex.Message}";
                }
            }
            else
            {
                _motor.Detener();
            }

            if (_pagina == Pagina.Sincronizacion) PaginaSincronizacion.PintarEstado();
        }

        internal void ReprogramarSincronizacion()
        {
            _temporizadorSync.Stop();
            var ajustes = Ajustes;
            if (!ajustes.SincronizacionAutomatica) return;
            _temporizadorSync.Interval = TimeSpan.FromMinutes(ajustes.MinutosSincronizacion);
            _temporizadorSync.Start();
        }

        /// Busca dispositivos de confianza en la red y sincroniza con los que estén listos.
        private async Task SincronizacionAutomaticaAsync()
        {
            if (_sincronizandoAuto || _cerrada || _motor.PuertoEscucha is null) return; // solo en red de confianza
            var ajustes = Ajustes;
            if (!ajustes.SincronizacionAutomatica) return;

            _sincronizandoAuto = true;
            try
            {
                var encontrados = await _motor.DescubrirAsync(ajustes.Puerto);
                foreach (var d in encontrados.Where(d => d.Estado == EstadoRemoto.Listo && EsConfiable(d.Ip)))
                {
                    if (_cerrada) return;
                    await _motor.SincronizarAsync(d.Ip, ajustes.Puerto);
                }
            }
            finally
            {
                _sincronizandoAuto = false;
            }
        }

        /// Activa la sincronización pidiendo la contraseña maestra (para derivar la clave; no se guarda).
        internal async Task<bool> ActivarSincronizacionAsync(XamlRoot raiz)
        {
            if (_bd.ClaveSync is null)
            {
                var contraseña = new PasswordBox { PlaceholderText = "Contraseña maestra", PasswordRevealMode = PasswordRevealMode.Peek };
                var error = new TextBlock { Foreground = Previsualizacion.Pincel(0xFF, 0xFF, 0x8A, 0x80), Visibility = Visibility.Collapsed };
                var contenido = new StackPanel { Spacing = 10 };
                contenido.Children.Add(new TextBlock
                {
                    Text = "Los dispositivos solo sincronizan si tienen la misma contraseña maestra. Con ella se comprueba " +
                           "el otro equipo (sin enviarla) y se cifra todo lo que viaja por la red.",
                    TextWrapping = TextWrapping.Wrap
                });
                contenido.Children.Add(contraseña);
                contenido.Children.Add(error);

                var dialogo = new ContentDialog
                {
                    XamlRoot = raiz,
                    Title = "Activar la sincronización",
                    Content = contenido,
                    PrimaryButtonText = "Activar",
                    CloseButtonText = "Cancelar",
                    DefaultButton = ContentDialogButton.Primary
                };
                dialogo.PrimaryButtonClick += async (_, a) =>
                {
                    var aplazamiento = a.GetDeferral();
                    string texto = contraseña.Password;
                    bool ok = await Task.Run(() => _bd.PrepararClaveSync(texto));
                    if (!ok)
                    {
                        a.Cancel = true;
                        error.Text = "Esa no es la contraseña maestra.";
                        error.Visibility = Visibility.Visible;
                    }
                    aplazamiento.Complete();
                };
                if (await dialogo.ShowAsync() != ContentDialogResult.Primary || _bd.ClaveSync is null) return false;
            }

            Ajustes.SincronizacionActivada = true;
            await ActualizarRedAsync();
            Mensaje("Sincronización activada.", InfoBarSeverity.Success);
            return true;
        }

        internal async Task DesactivarSincronizacionAsync()
        {
            Ajustes.SincronizacionActivada = false;
            _bd.OlvidarClaveSync();
            await ActualizarRedAsync();
            Mensaje("Sincronización desactivada; el puerto está cerrado.", InfoBarSeverity.Informational);
        }

        internal async Task<List<string>> CambiarContraseñaAsync(string actual, string nueva)
        {
            // Sin sesiones de sincronización a medias mientras se vuelve a cifrar todo
            using (await _motor.BloquearAsync())
                return await Task.Run(() => _bd.CambiarContraseña(actual, nueva));
        }

        // ───────────────────────── Ayuda ─────────────────────────

        private async void Ayuda_Click(object sender, RoutedEventArgs e)
        {
            var contenido = new StackPanel { Spacing = 6 };

            void Seccion(string titulo, string texto)
            {
                contenido.Children.Add(new TextBlock
                {
                    Text = titulo,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 16,
                    Margin = new Thickness(0, contenido.Children.Count == 0 ? 0 : 10, 0, 0)
                });
                contenido.Children.Add(new TextBlock { Text = texto, TextWrapping = TextWrapping.Wrap, Opacity = 0.85 });
            }

            Seccion("1. Entradas",
                "Cada fila de la tabla es una entrada. Pulsa «Añadir», rellena el formulario (verás el ID que tendrá), " +
                "revisa el resumen y confirma. La contraseña se rellena sola con la última generada (o la del " +
                "portapapeles) y la URL con la del navegador abierto, sin parámetros. Para borrar, selecciona una fila " +
                "y pulsa «Borrar».");
            Seccion("2. La tabla con el ratón",
                "• Doble clic izquierdo en una celda: copia su contenido. Si es un dato oculto o cifrado, no queda en el " +
                "historial del portapapeles y se borra pasado un tiempo (Ajustes).\n" +
                "• Doble clic derecho en una celda: la editas ahí mismo. Enter guarda (Ctrl+Enter en texto largo), Esc cancela.\n" +
                "• Doble clic izquierdo en un título de columna oculta (••••): muestra u oculta sus datos (👁).\n" +
                "• Doble clic derecho en un título de columna: ordena ascendente ▲ / descendente ▼.");
            Seccion("3. Buscador",
                "Escribe arriba a la derecha: se muestran las entradas que contienen ese texto en alguna columna, sin " +
                "distinguir mayúsculas. Las columnas ocultas solo se buscan si las has mostrado.");
            Seccion("4. Columnas",
                "• Cifrada (🔒): el valor se guarda cifrado con tu contraseña maestra.\n" +
                "• Oculta: en la tabla se muestra como ••••••••.\n" +
                "• Obligatoria: no se puede dejar vacía.  • Única: no puede repetirse (no en cifradas).\n" +
                "• ID: número único que se asigna solo.\n" +
                "• Auto (fechas): se pone la fecha de hoy al crear la entrada y al cambiar un campo cifrado.");
            Seccion("5. Generador de contraseñas",
                "Elige longitud y tipos de carácter (mayúsculas y minúsculas con ñ y ç, números y símbolos). La última " +
                "contraseña generada se pone sola al añadir una entrada durante unos minutos.");
            Seccion("6. Sincronización",
                "Entre equipos con la misma contraseña maestra y las mismas columnas. El puerto solo se abre en redes de " +
                "confianza (por SSID o MAC del router) y solo se habla con dispositivos de confianza (por SSID, MAC y/o IP). " +
                "Las entradas se identifican por su ID: las nuevas se copian, las borradas se borran y, si una entrada " +
                "cambió en los dos, gana la modificación más reciente. En Ajustes eliges qué cambios acepta este equipo.");
            Seccion("7. Modificar estructura",
                "Cambia nombres, tipos y opciones, reordena, añade o quita columnas, con previsualización. Si algo no " +
                "encaja no se cambia nada. Haz el mismo cambio en los equipos con los que sincronizas.");
            Seccion("8. Seguridad",
                "«Bloquear» (abajo a la izquierda) cierra la bóveda y vuelve a pedir la contraseña; también ocurre solo " +
                "tras un tiempo sin usar la app (Ajustes). La contraseña maestra no se guarda en ningún sitio: si la " +
                "olvidas, los datos cifrados no se pueden recuperar.");

            var dialogo = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = "Cómo usar Sello",
                Content = new ScrollViewer { Content = contenido, MaxHeight = 480, Padding = new Thickness(0, 0, 16, 0) },
                CloseButtonText = "Entendido",
                DefaultButton = ContentDialogButton.Close
            };
            await dialogo.ShowAsync();
        }

        // ───────────────────────── Utilidades ─────────────────────────

        private void Ocupado(bool ocupado)
        {
            AñadirBtn.IsEnabled = !ocupado;
            BorrarBtn.IsEnabled = !ocupado;
            ModificarBtn.IsEnabled = !ocupado;
            TablaLV.IsEnabled = !ocupado;
            BuscadorASB.IsEnabled = !ocupado;
            if (ocupado) Mensaje("Modificando la estructura en otra ventana…", InfoBarSeverity.Informational);
            else if (MensajeIB.Severity == InfoBarSeverity.Informational) MensajeIB.IsOpen = false;
        }

        internal void Mensaje(string texto, InfoBarSeverity severidad)
        {
            MensajeIB.Message = texto;
            MensajeIB.Severity = severidad;
            MensajeIB.IsOpen = true;
        }
    }
}
