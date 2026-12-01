using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Sello;

/// Página de ajustes. Cada cambio se guarda al momento en la propia base de datos.
public sealed partial class AjustesVista : UserControl
{
    private Main? _main;
    private bool _cargando;

    public AjustesVista()
    {
        InitializeComponent();
    }

    internal void Iniciar(Main main) => _main = main;

    internal void AlMostrar()
    {
        if (_main is null) return;
        var a = _main.Ajustes;
        _cargando = true;

        BloqueoNB.Value = a.MinutosBloqueo;
        PortapapelesNB.Value = a.SegundosPortapapeles;
        CaducidadNB.Value = a.MinutosContraseñaGenerada;

        LongitudNB.Value = a.LongitudGenerador;
        MayusculasTS.IsOn = a.GeneradorMayusculas;
        MinusculasTS.IsOn = a.GeneradorMinusculas;
        NumerosTS.IsOn = a.GeneradorNumeros;
        SimbolosTS.IsOn = a.GeneradorSimbolos;
        EnyeTS.IsOn = a.GeneradorEnyeCedilla;

        UsarGeneradaTS.IsOn = a.UsarContraseñaGenerada;
        LeerPortapapelesTS.IsOn = a.LeerPortapapeles;
        LeerUrlTS.IsOn = a.LeerUrlNavegador;

        SyncTS.IsOn = a.SincronizacionActivada && _main.Bd.ClaveSync is not null;
        PuertoNB.Value = a.Puerto;
        AutoTS.IsOn = a.SincronizacionAutomatica;
        IntervaloNB.Value = a.MinutosSincronizacion;
        SyncAñadirTS.IsOn = a.SyncAñadir;
        SyncBorrarTS.IsOn = a.SyncBorrar;
        SyncModificarTS.IsOn = a.SyncModificar;

        RutaT.Text = _main.Bd.Ruta;
        _cargando = false;
    }

    private void Numero_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_cargando || _main is null) return;
        if (double.IsNaN(args.NewValue)) { sender.Value = args.OldValue; return; }
        var a = _main.Ajustes;
        int v = (int)Math.Round(args.NewValue);

        if (sender == BloqueoNB) a.MinutosBloqueo = v;
        else if (sender == PortapapelesNB) a.SegundosPortapapeles = v;
        else if (sender == CaducidadNB) a.MinutosContraseñaGenerada = v;
        else if (sender == LongitudNB) a.LongitudGenerador = v;
        else if (sender == IntervaloNB) { a.MinutosSincronizacion = v; _main.ReprogramarSincronizacion(); }
        else if (sender == PuertoNB) { a.Puerto = v; _ = _main.ActualizarRedAsync(); }
    }

    private void Interruptor_Toggled(object sender, RoutedEventArgs e)
    {
        if (_cargando || _main is null || sender is not ToggleSwitch t) return;
        var a = _main.Ajustes;
        bool v = t.IsOn;

        if (t == MayusculasTS) a.GeneradorMayusculas = v;
        else if (t == MinusculasTS) a.GeneradorMinusculas = v;
        else if (t == NumerosTS) a.GeneradorNumeros = v;
        else if (t == SimbolosTS) a.GeneradorSimbolos = v;
        else if (t == EnyeTS) a.GeneradorEnyeCedilla = v;
        else if (t == UsarGeneradaTS) a.UsarContraseñaGenerada = v;
        else if (t == LeerPortapapelesTS) a.LeerPortapapeles = v;
        else if (t == LeerUrlTS) a.LeerUrlNavegador = v;
        else if (t == AutoTS) { a.SincronizacionAutomatica = v; _main.ReprogramarSincronizacion(); }
        else if (t == SyncAñadirTS) a.SyncAñadir = v;
        else if (t == SyncBorrarTS) a.SyncBorrar = v;
        else if (t == SyncModificarTS) a.SyncModificar = v;
    }

    private async void Sync_Toggled(object sender, RoutedEventArgs e)
    {
        if (_cargando || _main is null) return;
        if (SyncTS.IsOn)
        {
            // Pide la contraseña maestra para derivar la clave de sincronización; si se cancela, vuelve a off
            if (!await _main.ActivarSincronizacionAsync(XamlRoot))
            {
                _cargando = true;
                SyncTS.IsOn = false;
                _cargando = false;
            }
        }
        else
        {
            await _main.DesactivarSincronizacionAsync();
        }
    }

    private async void CambiarContraseña_Click(object sender, RoutedEventArgs e)
    {
        if (_main is null) return;
        if (NuevaPB.Password != RepetirPB.Password)
        {
            _main.Mensaje("La nueva contraseña y su repetición no coinciden.", InfoBarSeverity.Warning);
            return;
        }
        if (string.IsNullOrEmpty(NuevaPB.Password))
        {
            _main.Mensaje("Escribe la nueva contraseña.", InfoBarSeverity.Warning);
            return;
        }

        var confirmar = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "¿Cambiar la contraseña maestra?",
            Content = new TextBlock
            {
                Text = "Se volverán a cifrar todos los datos con la nueva contraseña. Si la olvidas, no se podrán recuperar.",
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = "Cambiar",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Close
        };
        if (await confirmar.ShowAsync() != ContentDialogResult.Primary) return;

        string actual = ActualPB.Password, nueva = NuevaPB.Password;
        CambiarBtn.IsEnabled = false;
        CambiandoPR.IsActive = true;
        var errores = await _main.CambiarContraseñaAsync(actual, nueva);
        CambiarBtn.IsEnabled = true;
        CambiandoPR.IsActive = false;

        if (errores.Count > 0)
        {
            _main.Mensaje(string.Join(" ", errores), InfoBarSeverity.Error);
            return;
        }
        ActualPB.Password = NuevaPB.Password = RepetirPB.Password = "";
        _main.Mensaje("Contraseña maestra cambiada.", InfoBarSeverity.Success);
    }

    private void AbrirCarpeta_Click(object sender, RoutedEventArgs e)
    {
        if (_main is null) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_main.Bd.Ruta}\"") { UseShellExecute = true });
        }
        catch (Exception)
        {
            _main.Mensaje("No se pudo abrir la carpeta.", InfoBarSeverity.Error);
        }
    }
}
