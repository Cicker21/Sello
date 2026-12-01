using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Sello;

/// Página de sincronización: estado de la red, redes y dispositivos de confianza, búsqueda y sincronización.
public sealed partial class SincronizacionVista : UserControl
{
    private Main? _main;
    private List<DispositivoEncontrado> _encontrados = new();

    public SincronizacionVista()
    {
        InitializeComponent();
    }

    internal void Iniciar(Main main)
    {
        _main = main;
        main.RegistroSyncCambiado += () => DispatcherQueue.TryEnqueue(PintarRegistro);
    }

    internal async void AlMostrar()
    {
        if (_main is null) return;
        PintarListas();
        PintarRegistro();
        PintarEstado();
        await _main.ActualizarRedAsync();
        PintarEstado();
    }

    // ───────────────────────── Estado ─────────────────────────

    internal void PintarEstado()
    {
        if (_main is null) return;
        var ajustes = _main.Ajustes;
        var red = _main.EstadoRed;
        bool activa = ajustes.SincronizacionActivada && _main.Bd.ClaveSync is not null;

        DesactivadaIB.IsOpen = !activa;
        SsidT.Text = red.Ssid ?? "— (no es Wi-Fi o falta el permiso de ubicación)";
        MacRouterT.Text = red.MacRouter ?? "—";
        IpT.Text = red.Ips.Count > 0 ? string.Join(", ", red.Ips) : "—";
        ConfiableT.Text = red.Confiable ? "Sí" : "No";
        ConfiarRedBtn.IsEnabled = !red.Confiable && (red.Ssid is not null || red.MacRouter is not null);

        int? escuchando = _main.Motor.PuertoEscucha;
        PuertoT.Text = escuchando is int p
            ? $"Abierto: escuchando en el puerto {p}."
            : !activa ? "Cerrado: la sincronización está desactivada."
            : !red.Confiable ? $"Cerrado: esta red no es de confianza (puerto configurado: {ajustes.Puerto})."
            : _main.ErrorServidor ?? $"Cerrado (puerto configurado: {ajustes.Puerto}).";

        BuscarBtn.IsEnabled = activa;
        SincronizarTodosBtn.IsEnabled = activa && _encontrados.Any(e => e.Estado == EstadoRemoto.Listo);
    }

    private async void Activar_Click(object sender, RoutedEventArgs e)
    {
        if (_main is null) return;
        if (await _main.ActivarSincronizacionAsync(XamlRoot)) PintarEstado();
    }

    private async void Actualizar_Click(object sender, RoutedEventArgs e)
    {
        if (_main is null) return;
        await _main.ActualizarRedAsync();
        PintarEstado();
    }

    private async void ConfiarRed_Click(object sender, RoutedEventArgs e)
    {
        if (_main is null) return;
        var red = _main.EstadoRed;
        // Con SSID basta; si no se puede leer (cable o sin permiso de ubicación), se usa la MAC del router
        if (red.Ssid is not null) _main.Bd.AñadirRed(red.Ssid, null);
        else _main.Bd.AñadirRed(null, red.MacRouter);
        await ConfianzaCambiadaAsync();
        _main.Mensaje("Esta red es ahora de confianza.", InfoBarSeverity.Success);
    }

    private async Task ConfianzaCambiadaAsync()
    {
        if (_main is null) return;
        PintarListas();
        await _main.ActualizarRedAsync();
        PintarEstado();
    }

    // ───────────────────────── Listas de confianza ─────────────────────────

    private static Grid Fila(string texto, string? detalle, RoutedEventHandler borrar)
    {
        var fila = new Grid { ColumnSpacing = 8, Padding = new Thickness(10, 6, 6, 6), Background = Previsualizacion.Pincel(0x10, 0xFF, 0xFF, 0xFF), CornerRadius = new CornerRadius(4) };
        fila.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        fila.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var textos = new StackPanel();
        textos.Children.Add(new TextBlock { Text = texto });
        if (detalle is not null) textos.Children.Add(new TextBlock { Text = detalle, FontSize = 12, Opacity = 0.65 });
        fila.Children.Add(textos);
        var boton = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, Padding = new Thickness(8) };
        ToolTipService.SetToolTip(boton, "Quitar");
        boton.Click += borrar;
        Grid.SetColumn(boton, 1);
        fila.Children.Add(boton);
        return fila;
    }

    private static string Lista(params (string nombre, string? valor)[] partes) =>
        string.Join("  ·  ", partes.Where(p => p.valor is not null).Select(p => $"{p.nombre}: {p.valor}"));

    private void PintarListas()
    {
        if (_main is null) return;
        var bd = _main.Bd;

        RedesSP.Children.Clear();
        foreach (var r in bd.RedesConfiables())
            RedesSP.Children.Add(Fila(Lista(("SSID", r.Ssid), ("MAC del router", r.Mac)), null, async (_, _) =>
            {
                bd.BorrarRed(r.Id);
                await ConfianzaCambiadaAsync();
            }));
        if (RedesSP.Children.Count == 0)
            RedesSP.Children.Add(new TextBlock { Text = "Ninguna todavía.", Opacity = 0.6 });

        DispositivosSP.Children.Clear();
        foreach (var d in bd.DispositivosConfiables())
            DispositivosSP.Children.Add(Fila(d.Nombre, Lista(("SSID", d.Ssid), ("MAC", d.Mac), ("IP", d.Ip)), async (_, _) =>
            {
                bd.BorrarDispositivo(d.Id);
                await ConfianzaCambiadaAsync();
            }));
        if (DispositivosSP.Children.Count == 0)
            DispositivosSP.Children.Add(new TextBlock { Text = "Ninguno todavía.", Opacity = 0.6 });
    }

    private async void AñadirRed_Click(object sender, RoutedEventArgs e)
    {
        if (_main is null) return;
        if (string.IsNullOrWhiteSpace(RedSsidTB.Text) && string.IsNullOrWhiteSpace(RedMacTB.Text))
        {
            _main.Mensaje("Indica el SSID, la MAC del router o ambos.", InfoBarSeverity.Warning);
            return;
        }
        _main.Bd.AñadirRed(RedSsidTB.Text, RedMacTB.Text);
        RedSsidTB.Text = RedMacTB.Text = "";
        await ConfianzaCambiadaAsync();
    }

    private async void AñadirDispositivo_Click(object sender, RoutedEventArgs e)
    {
        if (_main is null) return;
        if (string.IsNullOrWhiteSpace(DispSsidTB.Text) && string.IsNullOrWhiteSpace(DispMacTB.Text) &&
            string.IsNullOrWhiteSpace(DispIpTB.Text))
        {
            _main.Mensaje("Indica al menos el SSID, la MAC o la IP del dispositivo.", InfoBarSeverity.Warning);
            return;
        }
        if (!string.IsNullOrWhiteSpace(DispIpTB.Text) && !IPAddress.TryParse(DispIpTB.Text.Trim(), out _))
        {
            _main.Mensaje("La IP no es válida.", InfoBarSeverity.Warning);
            return;
        }
        _main.Bd.AñadirDispositivo(DispNombreTB.Text, DispSsidTB.Text, DispMacTB.Text, DispIpTB.Text);
        DispNombreTB.Text = DispSsidTB.Text = DispMacTB.Text = DispIpTB.Text = "";
        await ConfianzaCambiadaAsync();
    }

    // ───────────────────────── Búsqueda y sincronización ─────────────────────────

    private async void Buscar_Click(object sender, RoutedEventArgs e)
    {
        if (_main is null) return;
        BuscarBtn.IsEnabled = false;
        BuscandoPR.IsActive = true;
        BusquedaT.Text = "Buscando en la red local…";
        EncontradosSP.Children.Clear();

        _encontrados = await _main.Motor.DescubrirAsync(_main.Ajustes.Puerto);

        BuscandoPR.IsActive = false;
        BusquedaT.Text = _encontrados.Count == 0
            ? $"No se encontró ningún equipo con el puerto {_main.Ajustes.Puerto} abierto."
            : $"{_encontrados.Count} equipo(s) con Sello en la red.";
        PintarEncontrados();
        PintarEstado();
    }

    private void PintarEncontrados()
    {
        if (_main is null) return;
        EncontradosSP.Children.Clear();
        foreach (var d in _encontrados)
        {
            bool confiable = _main.EsConfiable(d.Ip);
            var fila = new Grid { ColumnSpacing = 8, Padding = new Thickness(10, 6, 6, 6), Background = Previsualizacion.Pincel(0x10, 0xFF, 0xFF, 0xFF), CornerRadius = new CornerRadius(4) };
            fila.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fila.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var textos = new StackPanel();
            textos.Children.Add(new TextBlock { Text = $"{d.Nombre ?? "Equipo"}  ({d.Ip})" });
            textos.Children.Add(new TextBlock
            {
                Text = d.Mensaje + (confiable ? " · de confianza" : " · no es de confianza"),
                FontSize = 12,
                Opacity = 0.65
            });
            fila.Children.Add(textos);

            var botones = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            if (!confiable)
            {
                var confiar = new Button { Content = "Confiar" };
                confiar.Click += async (_, _) =>
                {
                    var ip = d.Ip;
                    string? mac = await Task.Run(() => Red.Mac(ip));
                    _main.Bd.AñadirDispositivo(d.Nombre ?? ip.ToString(), _main.EstadoRed.Ssid, mac, ip.ToString());
                    await ConfianzaCambiadaAsync();
                    PintarEncontrados();
                    _main.Mensaje($"{d.Nombre ?? ip.ToString()} es ahora un dispositivo de confianza.", InfoBarSeverity.Success);
                };
                botones.Children.Add(confiar);
            }
            var sincronizar = new Button { Content = "Sincronizar", IsEnabled = confiable && d.Estado == EstadoRemoto.Listo };
            sincronizar.Click += async (_, _) => await SincronizarAsync(new[] { d });
            botones.Children.Add(sincronizar);
            Grid.SetColumn(botones, 1);
            fila.Children.Add(botones);

            EncontradosSP.Children.Add(fila);
        }
    }

    private async void SincronizarTodos_Click(object sender, RoutedEventArgs e) =>
        await SincronizarAsync(_encontrados.Where(d => d.Estado == EstadoRemoto.Listo && _main!.EsConfiable(d.Ip)).ToList());

    private async Task SincronizarAsync(IReadOnlyList<DispositivoEncontrado> dispositivos)
    {
        if (_main is null) return;
        if (dispositivos.Count == 0)
        {
            _main.Mensaje("No hay dispositivos de confianza listos para sincronizar.", InfoBarSeverity.Informational);
            return;
        }

        BuscandoPR.IsActive = true;
        SincronizarTodosBtn.IsEnabled = false;
        var mensajes = new List<string>();
        bool todoOk = true;
        foreach (var d in dispositivos)
        {
            var r = await _main.Motor.SincronizarAsync(d.Ip, _main.Ajustes.Puerto);
            mensajes.Add(r.Mensaje);
            todoOk &= r.Ok;
        }
        BuscandoPR.IsActive = false;
        PintarEstado();
        PintarRegistro();
        _main.Mensaje(string.Join(" ", mensajes), todoOk ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
    }

    // ───────────────────────── Historial ─────────────────────────

    private void PintarRegistro()
    {
        if (_main is null) return;
        ParesSP.Children.Clear();
        foreach (var p in _main.Bd.Pares())
        {
            string cuando = p.Ultima is not null && DateTime.TryParse(p.Ultima, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var f) ? f.ToLocalTime().ToString("g") : "nunca";
            ParesSP.Children.Add(new TextBlock { Text = $"{p.Nombre}: última sincronización {cuando}" });
        }
        if (ParesSP.Children.Count == 0)
            ParesSP.Children.Add(new TextBlock { Text = "Aún no se ha sincronizado con ningún dispositivo.", Opacity = 0.6 });

        RegistroT.Text = string.Join("\n", _main.RegistroSync.Reverse().Take(40));
    }
}
