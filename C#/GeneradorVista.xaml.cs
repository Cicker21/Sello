using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Sello;

/// Página del generador de contraseñas. Cada contraseña generada se recuerda un tiempo para proponerla al añadir.
public sealed partial class GeneradorVista : UserControl
{
    private Main? _main;
    private bool _cargando;

    public GeneradorVista()
    {
        InitializeComponent();
    }

    internal void Iniciar(Main main) => _main = main;

    /// Se llama al mostrar la página: carga las opciones por defecto de Ajustes y genera una contraseña.
    internal void AlMostrar()
    {
        if (_main is null) return;
        var o = _main.Ajustes.OpcionesGenerador;
        _cargando = true;
        LongitudSL.Value = o.Longitud;
        LongitudNB.Value = o.Longitud;
        MayusculasCB.IsChecked = o.Mayusculas;
        MinusculasCB.IsChecked = o.Minusculas;
        NumerosCB.IsChecked = o.Numeros;
        SimbolosCB.IsChecked = o.Simbolos;
        EnyeCB.IsChecked = o.EnyeCedilla;
        _cargando = false;
        Generar();
    }

    private OpcionesGenerador Opciones() => new()
    {
        Longitud = (int)LongitudSL.Value,
        Mayusculas = MayusculasCB.IsChecked == true,
        Minusculas = MinusculasCB.IsChecked == true,
        Numeros = NumerosCB.IsChecked == true,
        Simbolos = SimbolosCB.IsChecked == true,
        EnyeCedilla = EnyeCB.IsChecked == true
    };

    private void Generar()
    {
        if (_main is null || _cargando) return;
        var o = Opciones();
        EnyeCB.IsEnabled = o.Mayusculas || o.Minusculas;

        if (GeneradorContraseñas.Conjuntos(o).Count == 0)
        {
            ResultadoTB.Text = "";
            FortalezaPB.Value = 0;
            FortalezaT.Text = "Elige al menos un tipo de carácter.";
            return;
        }

        string contraseña = GeneradorContraseñas.Generar(o);
        ResultadoTB.Text = contraseña;

        double bits = GeneradorContraseñas.Entropia(o);
        FortalezaPB.Value = Math.Min(bits, FortalezaPB.Maximum);
        FortalezaT.Text = $"{GeneradorContraseñas.Fortaleza(bits)} · unos {bits:0} bits de entropía";

        int minutos = _main.Ajustes.MinutosContraseñaGenerada;
        MemoriaContraseña.Guardar(contraseña, TimeSpan.FromMinutes(minutos));
        AvisoT.Text = _main.Ajustes.UsarContraseñaGenerada
            ? $"Al añadir una entrada en los próximos {minutos} minutos, esta contraseña se pondrá sola en la columna de contraseña."
            : "Activa «Usar la última contraseña generada» en Ajustes para que se ponga sola al añadir una entrada.";
    }

    private void Generar_Click(object sender, RoutedEventArgs e) => Generar();
    private void Opcion_Click(object sender, RoutedEventArgs e) => Generar();

    private void Longitud_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (LongitudNB is null) return;
        if ((int)LongitudNB.Value != (int)e.NewValue) LongitudNB.Value = (int)e.NewValue;
        Generar();
    }

    private void LongitudNB_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (double.IsNaN(args.NewValue)) { sender.Value = LongitudSL.Value; return; }
        if ((int)LongitudSL.Value != (int)args.NewValue) LongitudSL.Value = (int)args.NewValue;
    }

    private void Copiar_Click(object sender, RoutedEventArgs e)
    {
        if (_main is null || ResultadoTB.Text.Length == 0) return;
        int segundos = _main.Ajustes.SegundosPortapapeles;
        if (Portapapeles.Copiar(ResultadoTB.Text, sensible: true, segundos))
            _main.Mensaje(segundos > 0
                ? $"Contraseña copiada. Se borrará del portapapeles en {segundos} s."
                : "Contraseña copiada.", InfoBarSeverity.Success);
        else
            _main.Mensaje("No se pudo acceder al portapapeles.", InfoBarSeverity.Error);
    }
}
