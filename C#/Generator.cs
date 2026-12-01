using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Sello;

/// Crea la base de datos: el usuario define las columnas (o las importa de un CSV).
public sealed partial class Generator : Window
{
    private readonly string _contraseña;
    private DatosCsv? _csv;

    public Generator(string contraseña)
    {
        _contraseña = contraseña;
        InitializeComponent();
        Ventanas.Dimensionar(this, 960, 760, redimensionable: true);

        Editor.Cargar(ColumnasPorDefecto());
        Editor.Columnas.CollectionChanged += (_, _) => ActualizarBotones();
        ActualizarBotones();
    }

    private static IEnumerable<DefinicionColumna> ColumnasPorDefecto() => new[]
    {
        new DefinicionColumna("ID", TipoColumna.Id),
        new DefinicionColumna("Sitio", TipoColumna.Texto),
        new DefinicionColumna("Usuario", TipoColumna.Texto),
        new DefinicionColumna("Email", TipoColumna.Email),
        new DefinicionColumna("Contraseña", TipoColumna.Contraseña),
        new DefinicionColumna("URL", TipoColumna.Url),
        new DefinicionColumna("Notas", TipoColumna.TextoLargo),
    };

    private void ActualizarBotones() => AñadirIdBtn.IsEnabled = !Editor.TieneId;

    private void AñadirColumna_Click(object sender, RoutedEventArgs e) => Editor.AñadirColumna();
    private void AñadirId_Click(object sender, RoutedEventArgs e) => Editor.AñadirId();

    // ───────────────────────── CSV ─────────────────────────

    private async void ImportarCsv_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(".csv");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));

        var archivo = await picker.PickSingleFileAsync();
        if (archivo is null) return;

        DatosCsv datos;
        try
        {
            datos = await Task.Run(() => ImportadorCsv.Leer(archivo.Path));
        }
        catch (Exception ex)
        {
            MostrarError("No se pudo leer el CSV", ex.Message);
            return;
        }

        if (Editor.Columnas.Count > 0)
        {
            var confirmar = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = "Importar CSV",
                Content = $"Las columnas actuales se sustituirán por las {datos.Cabecera.Length} columnas de \"{datos.NombreArchivo}\" (más un ID).",
                PrimaryButtonText = "Importar",
                CloseButtonText = "Cancelar",
                DefaultButton = ContentDialogButton.Primary
            };
            if (await confirmar.ShowAsync() != ContentDialogResult.Primary) return;
        }

        _csv = datos;
        Editor.Cargar(ImportadorCsv.GenerarColumnas(datos));

        EstadoCsvT.Text = $"{datos.NombreArchivo} · {datos.Filas.Count} filas · {datos.Cabecera.Length} columnas";
        EstadoCsv.Visibility = Visibility.Visible;
        ErrorIB.IsOpen = false;
    }

    private void QuitarCsv_Click(object sender, RoutedEventArgs e)
    {
        _csv = null;
        foreach (var c in Editor.Columnas) c.IndiceCsv = null;
        EstadoCsv.Visibility = Visibility.Collapsed;
        ErrorIB.IsOpen = false;
    }

    // ───────────────────────── Previsualizar ─────────────────────────

    private async void Previsualizar_Click(object sender, RoutedEventArgs e)
    {
        var cols = Editor.Columnas.ToList();
        if (cols.Count == 0)
        {
            MostrarError("Nada que previsualizar", "Añade al menos una columna.");
            return;
        }

        await Previsualizacion.MostrarAsync(Content.XamlRoot, cols, _csv, ids: null,
            _csv is null ? "" : $"filas de \"{_csv.NombreArchivo}\"");
    }

    // ───────────────────────── Crear ─────────────────────────

    private List<string> ValidarFormulario(List<DefinicionColumna> cols)
    {
        var errores = new List<string>();

        if (ConfirmarTF.Password != _contraseña)
            errores.Add("La confirmación no coincide con la contraseña introducida.");

        // Mismas reglas que aplica BaseDatos.Crear (al menos una columna de datos, etc.)
        errores.AddRange(BaseDatos.ValidarColumnas(cols));

        if (_csv is not null)
        {
            var erroresCsv = ImportadorCsv.Validar(cols, _csv);
            errores.AddRange(erroresCsv.Take(5).Select(er => er.Texto(cols)));
            if (erroresCsv.Count > 5)
                errores.Add($"… y {erroresCsv.Count - 5} error(es) más. Usa Previsualizar para verlos.");
        }

        return errores;
    }

    private async void Crear_Click(object sender, RoutedEventArgs e)
    {
        var cols = Editor.Columnas.ToList();
        var errores = ValidarFormulario(cols);
        if (errores.Count > 0)
        {
            MostrarError("No se puede crear la base de datos", string.Join("\n", errores));
            return;
        }

        ErrorIB.IsOpen = false;
        Ocupado(true);

        string ruta = BaseDatos.RutaPorDefecto;
        var csv = _csv;
        try
        {
            var bd = await Task.Run(() => BaseDatos.Crear(ruta, _contraseña, cols, csv));
            new Main(bd).Activate();
            Close();
        }
        catch (Exception ex)
        {
            Ocupado(false);
            MostrarError("No se pudo crear la base de datos", ex.Message);
        }
    }

    private void Cancelar_Click(object sender, RoutedEventArgs e)
    {
        new Inicio().Activate();
        Close();
    }

    private void Ocupado(bool ocupado)
    {
        CargandoPR.IsActive = ocupado;
        foreach (var b in new Control[] { CrearBtn, CancelarBtn, AñadirColumnaBtn, ImportarBtn, PrevisualizarBtn, ConfirmarTF, Editor })
            b.IsEnabled = !ocupado;
        AñadirIdBtn.IsEnabled = !ocupado && !Editor.TieneId;
    }

    private void MostrarError(string titulo, string mensaje)
    {
        ErrorIB.Title = titulo;
        ErrorIB.Message = mensaje;
        ErrorIB.IsOpen = true;
    }
}
