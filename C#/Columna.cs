using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Sello
{
    public enum TipoColumna
    {
        Id,
        Texto,
        TextoLargo,
        Numero,
        Fecha,
        Email,
        Url,
        Telefono,
        Contraseña,
        SiNo
    }

    public static class TiposColumna
    {
        /// Tipos que se ofrecen en el ComboBox (Id se añade con su propio botón).
        public static IReadOnlyList<TipoColumna> Seleccionables { get; } = new[]
        {
            TipoColumna.Texto, TipoColumna.TextoLargo, TipoColumna.Numero, TipoColumna.Fecha,
            TipoColumna.Email, TipoColumna.Url, TipoColumna.Telefono, TipoColumna.Contraseña,
            TipoColumna.SiNo
        };

        public static IReadOnlyList<string> NombresSeleccionables { get; } =
            System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(Seleccionables, Nombre));

        public static TipoColumna? Desde(string? nombre)
        {
            foreach (TipoColumna t in Enum.GetValues<TipoColumna>())
                if (Nombre(t) == nombre) return t;
            return null;
        }

        public static string Nombre(TipoColumna t) => t switch
        {
            TipoColumna.Id => "ID",
            TipoColumna.Texto => "Texto",
            TipoColumna.TextoLargo => "Texto largo",
            TipoColumna.Numero => "Número",
            TipoColumna.Fecha => "Fecha",
            TipoColumna.Email => "Email",
            TipoColumna.Url => "URL / IP",
            TipoColumna.Telefono => "Teléfono",
            TipoColumna.Contraseña => "Contraseña",
            TipoColumna.SiNo => "Sí/No",
            _ => t.ToString()
        };
    }

    /// Definición de una columna de la bóveda, editable desde Generator.
    public sealed class DefinicionColumna : INotifyPropertyChanged
    {
        private string _nombre = "";
        private TipoColumna _tipo = TipoColumna.Texto;
        private bool _cifrada;
        private bool _obligatoria;
        private bool _unica;
        private bool _oculta;
        private bool _autoFecha;

        public event PropertyChangedEventHandler? PropertyChanged;

        public DefinicionColumna() { }

        public DefinicionColumna(string nombre, TipoColumna tipo)
        {
            _nombre = nombre;
            Tipo = tipo; // aplica las reglas del tipo
        }

        public string Nombre
        {
            get => _nombre;
            set => Set(ref _nombre, value ?? "");
        }

        public TipoColumna Tipo
        {
            get => _tipo;
            set
            {
                bool cambiaDesdeId = _tipo == TipoColumna.Id && value != TipoColumna.Id;
                if (!Set(ref _tipo, value)) return;

                if (value == TipoColumna.Id)
                {
                    _cifrada = false;
                    _oculta = false;
                    _obligatoria = true;
                    _unica = true;
                }
                else if (cambiaDesdeId)
                {
                    _obligatoria = false;
                    _unica = false;
                }

                if (value == TipoColumna.Contraseña)
                {
                    _cifrada = true;
                    _oculta = true;
                    _unica = false;
                }

                if (value != TipoColumna.Fecha) _autoFecha = false;

                Notificar(nameof(Cifrada), nameof(Oculta), nameof(Obligatoria), nameof(Unica), nameof(AutoFecha),
                          nameof(EsId), nameof(NoEsId), nameof(PuedeSerUnica), nameof(EsFecha), nameof(TipoNombre));
            }
        }

        /// Puente para el ComboBox: nombre legible del tipo ("Texto largo", "Sí/No"…).
        public object TipoNombre
        {
            get => TiposColumna.Nombre(_tipo);
            set { if (TiposColumna.Desde(value as string) is TipoColumna t) Tipo = t; }
        }

        public bool Cifrada
        {
            get => _cifrada;
            set
            {
                if (EsId) value = false;
                if (!Set(ref _cifrada, value)) return;
                if (value && _unica)
                {
                    _unica = false;
                    Notificar(nameof(Unica));
                }
                Notificar(nameof(PuedeSerUnica));
            }
        }

        public bool Obligatoria
        {
            get => _obligatoria;
            set => Set(ref _obligatoria, EsId || value);
        }

        public bool Unica
        {
            get => _unica;
            set => Set(ref _unica, EsId || (value && !_cifrada));
        }

        public bool Oculta
        {
            get => _oculta;
            set => Set(ref _oculta, !EsId && value);
        }

        /// Solo para columnas Fecha: se pone la fecha de hoy al crear la entrada (si está vacía)
        /// y cada vez que se modifica un campo cifrado de la entrada.
        public bool AutoFecha
        {
            get => _autoFecha;
            set => Set(ref _autoFecha, EsFecha && value);
        }

        public int Orden { get; set; }

        /// Identificador SQL generado (c1, c2…). El nombre del usuario nunca entra en SQL.
        public string NombreSql { get; set; } = "";

        /// Columna del CSV importado de la que sale (solo en Generator; no se guarda).
        public int? IndiceCsv { get; set; }

        /// Copia independiente (para editar sin tocar la estructura en uso).
        public DefinicionColumna Clonar() => new()
        {
            _nombre = _nombre,
            _tipo = _tipo,
            _cifrada = _cifrada,
            _obligatoria = _obligatoria,
            _unica = _unica,
            _oculta = _oculta,
            _autoFecha = _autoFecha,
            Orden = Orden,
            NombreSql = NombreSql,
            IndiceCsv = IndiceCsv
        };

        public bool EsId => _tipo == TipoColumna.Id;
        public bool NoEsId => !EsId;
        public bool PuedeSerUnica => !EsId && !_cifrada;
        public bool EsFecha => _tipo == TipoColumna.Fecha;

        private bool Set<T>(ref T campo, T valor, [CallerMemberName] string? prop = null)
        {
            if (EqualityComparer<T>.Default.Equals(campo, valor))
            {
                // Aun así notificamos para que el control vuelva al valor real si se rechazó el cambio.
                Notificar(prop!);
                return false;
            }
            campo = valor;
            Notificar(prop!);
            return true;
        }

        private void Notificar(params string[] props)
        {
            foreach (var p in props)
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
        }
    }
}
