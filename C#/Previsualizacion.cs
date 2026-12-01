using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Sello;

/// Tabla de previsualización (5 filas) y celdas comunes a todas las tablas de la app.
internal static class Previsualizacion
{
    public const int Filas = 5;
    public const string Oculto = "••••••••";

    /// Muestra cómo quedarían las filas con la estructura <paramref name="cols"/>.
    /// Con <paramref name="datos"/> (CSV o entradas actuales) se usan sus 5 primeras filas convertidas;
    /// si no hay datos, filas de ejemplo que no se guardan.
    public static async Task MostrarAsync(XamlRoot raiz, IReadOnlyList<DefinicionColumna> cols,
                                          DatosCsv? datos, IReadOnlyList<long>? ids, string descripcionOrigen)
    {
        var tabla = new Grid { ColumnSpacing = 1, RowSpacing = 1, Background = Pincel(0x33, 0xFF, 0xFF, 0xFF) };
        foreach (var _ in cols) tabla.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        tabla.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int c = 0; c < cols.Count; c++)
            Colocar(tabla, CeldaCabecera(cols[c]), 0, c);

        string pie;
        var erroresColumna = new List<ErrorCelda>();

        if (datos is not null && datos.Filas.Count > 0)
        {
            var errores = ImportadorCsv.Validar(cols, datos);
            erroresColumna = errores.Where(er => er.Fila < 0).ToList();
            var porCelda = errores.Where(er => er.Fila >= 0)
                                  .GroupBy(er => (er.Fila, er.Columna))
                                  .ToDictionary(g => g.Key, g => g.First().Mensaje);

            int n = Math.Min(Filas, datos.Filas.Count);
            for (int f = 0; f < n; f++)
            {
                tabla.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int c = 0; c < cols.Count; c++)
                {
                    var col = cols[c];
                    string texto;
                    if (col.EsId) texto = (ids is not null ? ids[f] : f + 1).ToString();
                    else if (col.IndiceCsv is not int idx) texto = "";
                    else
                    {
                        string bruto = datos.Valor(f, idx);
                        texto = ImportadorCsv.TryNormalizar(col.Tipo, bruto, out var valor, out _)
                            ? ImportadorCsv.Mostrar(col.Tipo, valor)
                            : bruto;
                    }
                    if (col.Oculta && texto.Length > 0) texto = Oculto;

                    porCelda.TryGetValue((f, c), out var error);
                    Colocar(tabla, CeldaDato(texto, error), f + 1, c);
                }
            }

            pie = $"Mostrando {n} de {datos.Filas.Count} {descripcionOrigen}."
                + (errores.Count > 0 ? $" Hay {errores.Count} error(es) en total; las celdas en rojo no se pueden convertir." : "");
        }
        else
        {
            for (int f = 0; f < Filas; f++)
            {
                tabla.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int c = 0; c < cols.Count; c++)
                {
                    string texto = Ejemplo(cols[c].Tipo, f + 1);
                    if (cols[c].Oculta) texto = Oculto;
                    Colocar(tabla, CeldaDato(texto, null), f + 1, c);
                }
            }
            pie = "Datos de ejemplo: solo muestran el aspecto de la tabla y no se guardan.";
        }

        var contenido = new StackPanel { Spacing = 12 };
        contenido.Children.Add(new ScrollViewer
        {
            Content = tabla,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        contenido.Children.Add(new TextBlock { Text = pie, TextWrapping = TextWrapping.Wrap, Opacity = 0.75 });
        foreach (var er in erroresColumna)
        {
            contenido.Children.Add(new TextBlock
            {
                Text = er.Texto(cols),
                Foreground = Pincel(0xFF, 0xFF, 0x99, 0x99),
                TextWrapping = TextWrapping.Wrap
            });
        }

        var dialogo = new ContentDialog
        {
            XamlRoot = raiz,
            Title = "Previsualización",
            Content = contenido,
            CloseButtonText = "Cerrar",
            DefaultButton = ContentDialogButton.Close
        };
        dialogo.Resources["ContentDialogMaxWidth"] = 1400.0;
        await dialogo.ShowAsync();
    }

    // ───────────────────────── Celdas comunes ─────────────────────────

    public static void Colocar(Grid tabla, FrameworkElement celda, int fila, int columna)
    {
        Grid.SetRow(celda, fila);
        Grid.SetColumn(celda, columna);
        tabla.Children.Add(celda);
    }

    public static Border CeldaCabecera(DefinicionColumna col, string sufijo = "")
    {
        var panel = new StackPanel { Spacing = 2 };
        panel.Children.Add(new TextBlock
        {
            Text = (col.Cifrada ? "🔒 " : "") + (string.IsNullOrWhiteSpace(col.Nombre) ? "(sin nombre)" : col.Nombre) + sufijo,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        panel.Children.Add(new TextBlock
        {
            Text = TiposColumna.Nombre(col.Tipo) + (col.Cifrada ? " · cifrada" : ""),
            FontSize = 11,
            Opacity = 0.7
        });
        return new Border
        {
            Child = panel,
            Padding = new Thickness(10, 6, 10, 6),
            Background = Pincel(0xFF, 0x2E, 0x3A, 0x5C),
            MinWidth = 90
        };
    }

    public static FrameworkElement CeldaDato(string texto, string? error)
    {
        var tb = new TextBlock
        {
            Text = texto,
            MaxWidth = 240,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 2,
            TextWrapping = TextWrapping.Wrap
        };
        var borde = new Border
        {
            Child = tb,
            Padding = new Thickness(10, 6, 10, 6),
            Background = error is null ? Pincel(0xFF, 0x26, 0x26, 0x26) : Pincel(0xFF, 0x5C, 0x1E, 0x1E)
        };
        if (error is not null) ToolTipService.SetToolTip(borde, error);
        return borde;
    }

    public static string Ejemplo(TipoColumna tipo, int n) => tipo switch
    {
        TipoColumna.Id => n.ToString(),
        TipoColumna.Texto => $"Ejemplo {n}",
        TipoColumna.TextoLargo => $"Primera línea de la nota {n}…",
        TipoColumna.Numero => ImportadorCsv.Mostrar(TipoColumna.Numero, 10.5 * n),
        TipoColumna.Fecha => DateTime.Today.AddDays(-n).ToString("d"),
        TipoColumna.Email => $"usuario{n}@ejemplo.com",
        TipoColumna.Url => $"https://ejemplo{n}.com",
        TipoColumna.Telefono => $"+34 600 000 00{n}",
        TipoColumna.Contraseña => $"Ab{n}$kP9!x",
        TipoColumna.SiNo => n % 2 == 1 ? "Sí" : "No",
        _ => ""
    };

    public static SolidColorBrush Pincel(byte a, byte r, byte g, byte b) =>
        new(Windows.UI.Color.FromArgb(a, r, g, b));
}
