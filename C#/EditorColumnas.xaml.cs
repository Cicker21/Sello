using System.Collections.ObjectModel;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Sello;

/// Lista editable de columnas (nombre, tipo, cifrada, obligatoria, única, oculta, orden).
public sealed partial class EditorColumnas : UserControl
{
    public ObservableCollection<DefinicionColumna> Columnas { get; } = new();

    public bool TieneId => Columnas.Any(c => c.EsId);

    public EditorColumnas()
    {
        InitializeComponent();
    }

    public void Cargar(System.Collections.Generic.IEnumerable<DefinicionColumna> columnas)
    {
        Columnas.Clear();
        foreach (var c in columnas) Columnas.Add(c);
    }

    public void AñadirColumna()
    {
        Columnas.Add(new DefinicionColumna($"Columna {Columnas.Count + 1}", TipoColumna.Texto));
        ColumnasLV.ScrollIntoView(Columnas[^1]);
    }

    public void AñadirId()
    {
        if (TieneId) return;
        Columnas.Insert(0, new DefinicionColumna("ID", TipoColumna.Id));
        ColumnasLV.ScrollIntoView(Columnas[0]);
    }

    private static DefinicionColumna? ColumnaDe(object sender) =>
        (sender as FrameworkElement)?.DataContext as DefinicionColumna;

    private void Subir_Click(object sender, RoutedEventArgs e)
    {
        if (ColumnaDe(sender) is not { } c) return;
        int i = Columnas.IndexOf(c);
        if (i > 0) Columnas.Move(i, i - 1);
    }

    private void Bajar_Click(object sender, RoutedEventArgs e)
    {
        if (ColumnaDe(sender) is not { } c) return;
        int i = Columnas.IndexOf(c);
        if (i >= 0 && i < Columnas.Count - 1) Columnas.Move(i, i + 1);
    }

    private void Eliminar_Click(object sender, RoutedEventArgs e)
    {
        if (ColumnaDe(sender) is { } c) Columnas.Remove(c);
    }
}
