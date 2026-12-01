using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Sello;

/// Modifica la estructura de una bóveda abierta (con previsualización sobre las entradas reales).
public sealed partial class Estructura : Window
{
    private readonly BaseDatos _bd;
    private readonly MotorSync _motor;
    private readonly Action _alAplicar;

    internal Estructura(BaseDatos bd, MotorSync motor, Action alAplicar)
    {
        _bd = bd;
        _motor = motor;
        _alAplicar = alAplicar;
        InitializeComponent();
        Ventanas.Dimensionar(this, 960, 700, redimensionable: true);

        Editor.Columnas.CollectionChanged += (_, _) => ActualizarBotones();
        Editor.Cargar(_bd.ColumnasParaEditar());
        ActualizarBotones();
    }

    private void ActualizarBotones() => AñadirIdBtn.IsEnabled = !Editor.TieneId;

    private void AñadirColumna_Click(object sender, RoutedEventArgs e) => Editor.AñadirColumna();
    private void AñadirId_Click(object sender, RoutedEventArgs e) => Editor.AñadirId();

    private void Deshacer_Click(object sender, RoutedEventArgs e)
    {
        Editor.Cargar(_bd.ColumnasParaEditar());
        ErrorIB.IsOpen = false;
    }

    private async void Previsualizar_Click(object sender, RoutedEventArgs e)
    {
        var cols = Editor.Columnas.ToList();
        if (cols.Count == 0)
        {
            MostrarError("Nada que previsualizar", "Añade al menos una columna.");
            return;
        }

        var datos = _bd.ComoDatos(out var ids);
        await Previsualizacion.MostrarAsync(Content.XamlRoot, cols, datos, ids,
            "entradas, convertidas a la nueva estructura");
    }

    private async void Aplicar_Click(object sender, RoutedEventArgs e)
    {
        var cols = Editor.Columnas.ToList();

        var errores = BaseDatos.ValidarColumnas(cols);
        if (errores.Count > 0)
        {
            MostrarError("No se pueden aplicar los cambios", string.Join("\n", errores));
            return;
        }

        // Columnas actuales que ya no aparecen: se perderán sus datos
        var usadas = cols.Where(c => c.IndiceCsv is not null).Select(c => c.IndiceCsv!.Value).ToHashSet();
        var eliminadas = _bd.Columnas.Where((c, i) => !usadas.Contains(i)).Select(c => c.Nombre).ToList();
        int entradas = _bd.LeerRegistros().Count;

        var texto = $"Se reescribirán {entradas} entrada(s) con la nueva estructura.";
        if (eliminadas.Count > 0)
            texto += $"\n\nSe eliminarán estas columnas y todos sus datos: {string.Join(", ", eliminadas)}.";
        texto += "\n\nEsta acción no se puede deshacer.";

        var confirmar = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "¿Aplicar los cambios?",
            Content = new TextBlock { Text = texto, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Aplicar",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Close
        };
        if (await confirmar.ShowAsync() != ContentDialogResult.Primary) return;

        Ocupado(true);
        List<string> resultado;
        // Sin sesiones de sincronización a medias mientras cambian las columnas
        using (await _motor.BloquearAsync())
            resultado = await Task.Run(() => _bd.ModificarEstructura(cols));
        Ocupado(false);

        if (resultado.Count > 0)
        {
            MostrarError("No se pudieron aplicar los cambios", string.Join("\n", resultado));
            return;
        }

        _alAplicar();
        Close();
    }

    private void Cancelar_Click(object sender, RoutedEventArgs e) => Close();

    private void Ocupado(bool ocupado)
    {
        CargandoPR.IsActive = ocupado;
        foreach (var c in new Control[] { AplicarBtn, CancelarBtn, AñadirColumnaBtn, PrevisualizarBtn, DeshacerBtn, Editor })
            c.IsEnabled = !ocupado;
        AñadirIdBtn.IsEnabled = !ocupado && !Editor.TieneId;
    }

    private void MostrarError(string titulo, string mensaje)
    {
        ErrorIB.Title = titulo;
        ErrorIB.Message = mensaje;
        ErrorIB.IsOpen = true;
    }
}
