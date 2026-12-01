using System.Globalization;

namespace Sello
{
    /// Ajustes de la bóveda, guardados en la tabla _ajustes (clave → valor). Cada propiedad tiene su valor por defecto.
    internal sealed class Ajustes
    {
        private readonly BaseDatos _bd;

        public Ajustes(BaseDatos bd) => _bd = bd;

        private bool Bool(string clave, bool defecto) =>
            _bd.Ajuste(clave) is string v ? v == "1" : defecto;

        private void PonerBool(string clave, bool valor) => _bd.GuardarAjuste(clave, valor ? "1" : "0");

        private int Entero(string clave, int defecto, int min, int max) =>
            int.TryParse(_bd.Ajuste(clave), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)
                ? System.Math.Clamp(v, min, max)
                : defecto;

        private void PonerEntero(string clave, int valor) => _bd.GuardarAjuste(clave, valor.ToString(CultureInfo.InvariantCulture));

        // ── Seguridad ──

        /// Segundos hasta borrar del portapapeles un dato sensible copiado (0 = no se borra).
        public int SegundosPortapapeles { get => Entero("seguridad.portapapeles_segundos", 30, 0, 3600); set => PonerEntero("seguridad.portapapeles_segundos", value); }

        /// Minutos sin actividad hasta bloquear y volver a pedir la contraseña (0 = nunca).
        public int MinutosBloqueo { get => Entero("seguridad.bloqueo_minutos", 10, 0, 1440); set => PonerEntero("seguridad.bloqueo_minutos", value); }

        /// Minutos que se recuerda la última contraseña generada para usarla al añadir.
        public int MinutosContraseñaGenerada { get => Entero("seguridad.caducidad_generada_minutos", 5, 1, 120); set => PonerEntero("seguridad.caducidad_generada_minutos", value); }

        // ── Generador ──

        public int LongitudGenerador { get => Entero("generador.longitud", 20, GeneradorContraseñas.LongitudMinima, GeneradorContraseñas.LongitudMaxima); set => PonerEntero("generador.longitud", value); }
        public bool GeneradorMayusculas { get => Bool("generador.mayusculas", true); set => PonerBool("generador.mayusculas", value); }
        public bool GeneradorMinusculas { get => Bool("generador.minusculas", true); set => PonerBool("generador.minusculas", value); }
        public bool GeneradorNumeros { get => Bool("generador.numeros", true); set => PonerBool("generador.numeros", value); }
        public bool GeneradorSimbolos { get => Bool("generador.simbolos", true); set => PonerBool("generador.simbolos", value); }
        public bool GeneradorEnyeCedilla { get => Bool("generador.enye_cedilla", true); set => PonerBool("generador.enye_cedilla", value); }

        public OpcionesGenerador OpcionesGenerador => new()
        {
            Longitud = LongitudGenerador,
            Mayusculas = GeneradorMayusculas,
            Minusculas = GeneradorMinusculas,
            Numeros = GeneradorNumeros,
            Simbolos = GeneradorSimbolos,
            EnyeCedilla = GeneradorEnyeCedilla
        };

        // ── Añadir entradas ──

        public bool UsarContraseñaGenerada { get => Bool("añadir.usar_generada", true); set => PonerBool("añadir.usar_generada", value); }
        public bool LeerPortapapeles { get => Bool("añadir.leer_portapapeles", true); set => PonerBool("añadir.leer_portapapeles", value); }
        public bool LeerUrlNavegador { get => Bool("añadir.leer_url", true); set => PonerBool("añadir.leer_url", value); }

        // ── Sincronización ──

        public bool SincronizacionActivada { get => Bool("sync.activada", false); set => PonerBool("sync.activada", value); }
        public int Puerto { get => Entero("sync.puerto", MotorSync.PuertoPorDefecto, 1024, 65535); set => PonerEntero("sync.puerto", value); }
        public bool SincronizacionAutomatica { get => Bool("sync.auto", false); set => PonerBool("sync.auto", value); }
        public int MinutosSincronizacion { get => Entero("sync.intervalo_minutos", 5, 1, 1440); set => PonerEntero("sync.intervalo_minutos", value); }
        public bool SyncAñadir { get => Bool("sync.añadir", true); set => PonerBool("sync.añadir", value); }
        public bool SyncBorrar { get => Bool("sync.borrar", true); set => PonerBool("sync.borrar", value); }
        public bool SyncModificar { get => Bool("sync.modificar", true); set => PonerBool("sync.modificar", value); }

        public OpcionesSync OpcionesSync => new() { Añadir = SyncAñadir, Borrar = SyncBorrar, Modificar = SyncModificar };
    }
}
