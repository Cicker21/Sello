using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Sello
{
    public enum ErrorApertura
    {
        Ninguno,
        ContraseñaIncorrecta,
        ArchivoNoValido
    }

    /// Resultado de abrir la bóveda: o hay base de datos, o hay un error. Sin excepciones hacia la UI.
    internal sealed record ResultadoApertura(BaseDatos? Bd, ErrorApertura Error)
    {
        public bool Ok => Bd is not null;

        public string Mensaje => Error switch
        {
            ErrorApertura.ContraseñaIncorrecta => "Contraseña incorrecta.",
            ErrorApertura.ArchivoNoValido => "El archivo de la base de datos está dañado o no es de Sello.",
            _ => ""
        };
    }

    /// Una entrada de la bóveda. <see cref="Valores"/> va en paralelo a <see cref="BaseDatos.Columnas"/>,
    /// ya descifrado y normalizado (double, long, string o null). Uuid y Modificado son internos (sincronización).
    internal sealed record Registro(long Id, string Uuid, string Modificado, object?[] Valores);

    public sealed record RedConfiable(long Id, string? Ssid, string? Mac);
    public sealed record DispositivoConfiable(long Id, string Nombre, string? Ssid, string? Mac, string? Ip);
    public sealed record ParSync(string Dispositivo, string Nombre, long LineaBase, string? Ultima);

    /// Bóveda SQLite. El archivo no va cifrado; las celdas de las columnas marcadas
    /// como cifradas se cifran con <see cref="SesionCifrado"/>.
    internal sealed class BaseDatos : IDisposable
    {
        private const string TextoVerificador = "Sello";
        private const string ContextoVerificador = "verificador";
        private const int VersionEsquema = 2;
        private const string NoDescifrable = "⚠ no se puede descifrar";
        private static readonly byte[] SalSincronizacion = Encoding.UTF8.GetBytes("Sello/sincronizacion/v1");

        private readonly string _ruta;
        private readonly bool _poseeSesion;

        public SqliteConnection Conexion { get; }
        public SesionCifrado Sesion { get; private set; }
        public IReadOnlyList<DefinicionColumna> Columnas { get; private set; } = Array.Empty<DefinicionColumna>();

        /// Clave para autenticar y cifrar la sincronización (derivada de la contraseña maestra). Null si no está activada.
        public byte[]? ClaveSync { get; private set; }

        /// Identificador único de este dispositivo (se crea con la bóveda o al migrar).
        public string DispositivoId { get; private set; } = "";

        public string Ruta => _ruta;

        private BaseDatos(string ruta, SqliteConnection conexion, SesionCifrado sesion, bool poseeSesion = true)
        {
            _ruta = ruta;
            Conexion = conexion;
            Sesion = sesion;
            _poseeSesion = poseeSesion;
        }

        public static string RutaPorDefecto
        {
            get
            {
                string carpeta = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sello");
                Directory.CreateDirectory(carpeta);
                return Path.Combine(carpeta, "sello.db");
            }
        }

        public static bool Existe(string ruta) => File.Exists(ruta);

        private static SqliteConnection NuevaConexion(string ruta, SqliteOpenMode modo) =>
            new(new SqliteConnectionStringBuilder
            {
                DataSource = ruta,
                Mode = modo,
                Pooling = false,
                DefaultTimeout = 30
            }.ToString());

        private static string Ahora() => DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
        private static string Hoy() => DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        private static string NuevoUuid() => Guid.NewGuid().ToString("N");

        // ───────────────────────── Crear ─────────────────────────

        /// Reglas de las columnas que toda bóveda debe cumplir. Las usan Generator y Estructura para avisar
        /// al usuario, y Crear / ModificarEstructura como última barrera (antes de tocar el disco).
        public static List<string> ValidarColumnas(IReadOnlyList<DefinicionColumna> cols)
        {
            var errores = new List<string>();

            if (!cols.Any(c => !c.EsId))
                errores.Add("Añade al menos una columna además del ID.");

            if (cols.Count(c => c.EsId) > 1)
                errores.Add("Solo puede haber una columna ID.");

            if (cols.Any(c => string.IsNullOrWhiteSpace(c.Nombre)))
                errores.Add("Todas las columnas necesitan un nombre.");

            var repetidos = cols.Where(c => !string.IsNullOrWhiteSpace(c.Nombre))
                                .GroupBy(c => c.Nombre.Trim(), StringComparer.OrdinalIgnoreCase)
                                .Where(g => g.Count() > 1)
                                .Select(g => g.Key)
                                .ToList();
            if (repetidos.Count > 0)
                errores.Add($"Nombres repetidos: {string.Join(", ", repetidos)}.");

            return errores;
        }

        public static BaseDatos Crear(string ruta, string contraseña,
                                      IReadOnlyList<DefinicionColumna> columnas,
                                      DatosCsv? datos = null)
        {
            // Última barrera: nunca se crea una bóveda sin columnas o con columnas inválidas
            var errores = ValidarColumnas(columnas);
            if (errores.Count > 0)
                throw new ArgumentException(string.Join(" ", errores), nameof(columnas));

            if (File.Exists(ruta))
                throw new IOException("Ya existe una base de datos en esa ruta.");

            var cols = columnas.ToList();
            for (int i = 0; i < cols.Count; i++)
            {
                cols[i].Orden = i;
                cols[i].NombreSql = $"c{i + 1}";
            }

            byte[] sal = SesionCifrado.NuevaSal();
            var sesion = new SesionCifrado(contraseña, sal);
            var conexion = NuevaConexion(ruta, SqliteOpenMode.ReadWriteCreate);

            try
            {
                conexion.Open();
                using var tx = conexion.BeginTransaction();

                Ejecutar(conexion, tx, """
                    CREATE TABLE _meta (clave TEXT PRIMARY KEY, valor BLOB NOT NULL);
                    CREATE TABLE _columnas (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        nombre TEXT NOT NULL,
                        nombre_sql TEXT NOT NULL UNIQUE,
                        tipo TEXT NOT NULL,
                        cifrada INTEGER NOT NULL,
                        obligatoria INTEGER NOT NULL,
                        unica INTEGER NOT NULL,
                        oculta INTEGER NOT NULL,
                        orden INTEGER NOT NULL,
                        auto_fecha INTEGER NOT NULL DEFAULT 0);
                    """);
                CrearTablasSistema(conexion, tx);

                string dispositivo = NuevoUuid();
                GuardarMeta(conexion, tx, "sal", sal);
                GuardarMeta(conexion, tx, "iteraciones", SesionCifrado.Iteraciones.ToString());
                GuardarMeta(conexion, tx, "version_esquema", VersionEsquema.ToString());
                GuardarMeta(conexion, tx, "verificador", sesion.Cifrar(TextoVerificador, ContextoVerificador));
                GuardarMeta(conexion, tx, "dispositivo_id", dispositivo);

                InsertarDefiniciones(conexion, tx, cols);
                Ejecutar(conexion, tx, SqlCrearRegistros(cols, "registros"));

                var bd = new BaseDatos(ruta, conexion, sesion) { Columnas = cols, DispositivoId = dispositivo };

                if (datos is not null && datos.Filas.Count > 0)
                    bd.InsertarFilas(tx, "registros", cols, datos, origen: null);

                tx.Commit();
                ActivarWal(conexion);
                return bd;
            }
            catch
            {
                conexion.Dispose();
                sesion.Dispose();
                try { File.Delete(ruta); } catch { /* si no se puede borrar, se deja */ }
                throw;
            }
        }

        private static void ActivarWal(SqliteConnection conexion)
        {
            // WAL permite leer mientras otra conexión (la sincronización) escribe
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode = WAL;";
            cmd.ExecuteNonQuery();
        }

        private static void CrearTablasSistema(SqliteConnection conexion, SqliteTransaction tx)
        {
            Ejecutar(conexion, tx, """
                CREATE TABLE IF NOT EXISTS _ajustes (clave TEXT PRIMARY KEY, valor TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS _redes (
                    id INTEGER PRIMARY KEY AUTOINCREMENT, ssid TEXT, mac TEXT);
                CREATE TABLE IF NOT EXISTS _dispositivos (
                    id INTEGER PRIMARY KEY AUTOINCREMENT, nombre TEXT NOT NULL, ssid TEXT, mac TEXT, ip TEXT);
                CREATE TABLE IF NOT EXISTS _pares (
                    dispositivo TEXT PRIMARY KEY, nombre TEXT NOT NULL,
                    linea_base INTEGER NOT NULL DEFAULT 0, ultima TEXT);
                """);
        }

        /// Pone al día una bóveda creada con una versión anterior (solo se llama tras verificar la contraseña).
        private void Migrar()
        {
            using var tx = Conexion.BeginTransaction();
            CrearTablasSistema(Conexion, tx);

            if (!TieneColumna(Conexion, tx, "_columnas", "auto_fecha"))
                Ejecutar(Conexion, tx, "ALTER TABLE _columnas ADD COLUMN auto_fecha INTEGER NOT NULL DEFAULT 0;");

            if (!TieneColumna(Conexion, tx, "registros", "_uuid"))
            {
                Ejecutar(Conexion, tx, """
                    ALTER TABLE registros ADD COLUMN _uuid TEXT;
                    ALTER TABLE registros ADD COLUMN _modificado TEXT;
                    """);
                var ids = new List<long>();
                using (var cmd = Conexion.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "SELECT rowid FROM registros";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) ids.Add(r.GetInt64(0));
                }
                using (var cmd = Conexion.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "UPDATE registros SET _uuid = $u, _modificado = $m WHERE rowid = $id";
                    var pu = cmd.Parameters.Add("$u", SqliteType.Text);
                    var pm = cmd.Parameters.Add("$m", SqliteType.Text);
                    var pid = cmd.Parameters.Add("$id", SqliteType.Integer);
                    foreach (long id in ids)
                    {
                        pu.Value = NuevoUuid();
                        pm.Value = Ahora();
                        pid.Value = id;
                        cmd.ExecuteNonQuery();
                    }
                }
                Ejecutar(Conexion, tx, "CREATE UNIQUE INDEX IF NOT EXISTS ix_registros_uuid ON registros(_uuid);");
            }

            if (LeerMeta(Conexion, "dispositivo_id", tx) is not string)
                GuardarMeta(Conexion, tx, "dispositivo_id", NuevoUuid());
            GuardarMeta(Conexion, tx, "version_esquema", VersionEsquema.ToString());
            tx.Commit();
        }

        private static bool TieneColumna(SqliteConnection con, SqliteTransaction tx, string tabla, string columna)
        {
            using var cmd = con.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{tabla}') WHERE name = $c";
            cmd.Parameters.AddWithValue("$c", columna);
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
        }

        private static void InsertarDefiniciones(SqliteConnection conexion, SqliteTransaction tx, List<DefinicionColumna> cols)
        {
            foreach (var c in cols)
            {
                using var cmd = conexion.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO _columnas (nombre, nombre_sql, tipo, cifrada, obligatoria, unica, oculta, orden, auto_fecha)
                    VALUES ($n, $s, $t, $c, $o, $u, $h, $r, $a)
                    """;
                cmd.Parameters.AddWithValue("$n", c.Nombre.Trim());
                cmd.Parameters.AddWithValue("$s", c.NombreSql);
                cmd.Parameters.AddWithValue("$t", c.Tipo.ToString());
                cmd.Parameters.AddWithValue("$c", c.Cifrada);
                cmd.Parameters.AddWithValue("$o", c.Obligatoria);
                cmd.Parameters.AddWithValue("$u", c.Unica);
                cmd.Parameters.AddWithValue("$h", c.Oculta);
                cmd.Parameters.AddWithValue("$r", c.Orden);
                cmd.Parameters.AddWithValue("$a", c.AutoFecha);
                cmd.ExecuteNonQuery();
            }
        }

        /// Columna que hace de rowid en la tabla: el ID del usuario o una interna.
        private static string ColumnaRowId(IEnumerable<DefinicionColumna> cols) =>
            cols.FirstOrDefault(c => c.EsId)?.NombreSql ?? "_rowid";

        private static string SqlCrearRegistros(List<DefinicionColumna> cols, string tabla)
        {
            var defs = new List<string>();
            if (!cols.Any(c => c.EsId))
                defs.Add("_rowid INTEGER PRIMARY KEY AUTOINCREMENT");

            foreach (var c in cols)
            {
                if (c.EsId)
                {
                    defs.Add($"{c.NombreSql} INTEGER PRIMARY KEY AUTOINCREMENT");
                    continue;
                }

                string tipoSql = c.Cifrada ? "TEXT" : c.Tipo switch
                {
                    TipoColumna.Numero => "REAL",
                    TipoColumna.SiNo => "INTEGER",
                    _ => "TEXT"
                };
                var sb = new StringBuilder($"{c.NombreSql} {tipoSql}");
                if (c.Obligatoria) sb.Append(" NOT NULL");
                if (c.Unica) sb.Append(" UNIQUE");
                defs.Add(sb.ToString());
            }

            // Internas: identidad para detectar colisiones al sincronizar y fecha de la última modificación
            defs.Add("_uuid TEXT NOT NULL UNIQUE");
            defs.Add("_modificado TEXT NOT NULL");

            return $"CREATE TABLE {tabla} (\n    {string.Join(",\n    ", defs)});";
        }

        /// Inserta filas de texto (CSV o entradas convertidas) normalizándolas y cifrando lo que toque.
        /// Con <paramref name="origen"/> se conservan el ID, el UUID y la fecha de modificación de cada fila.
        private void InsertarFilas(SqliteTransaction tx, string tabla, List<DefinicionColumna> cols,
                                   DatosCsv datos, IReadOnlyList<Registro>? origen)
        {
            var colsDatos = cols.Where(c => !c.EsId).ToList();
            var nombres = colsDatos.Select(c => c.NombreSql).ToList();
            nombres.Add("_uuid");
            nombres.Add("_modificado");
            if (origen is not null) nombres.Add(ColumnaRowId(cols));

            using var cmd = Conexion.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                $"INSERT INTO {tabla} ({string.Join(", ", nombres)}) " +
                $"VALUES ({string.Join(", ", nombres.Select((_, i) => "$p" + i))})";
            var parametros = nombres.Select((_, i) => cmd.Parameters.Add(new SqliteParameter("$p" + i, null))).ToList();
            int n = colsDatos.Count;

            for (int f = 0; f < datos.Filas.Count; f++)
            {
                for (int i = 0; i < n; i++)
                {
                    var col = colsDatos[i];
                    object? valor = null;
                    if (col.IndiceCsv is int idx &&
                        !ImportadorCsv.TryNormalizar(col.Tipo, datos.Valor(f, idx), out valor, out var error))
                    {
                        throw new InvalidDataException($"Fila {f + 1}, {col.Nombre}: {error}");
                    }
                    if (valor is null && origen is null && col.AutoFecha) valor = Hoy();
                    parametros[i].Value = Guardable(col, valor);
                }
                parametros[n].Value = origen?[f].Uuid ?? NuevoUuid();
                parametros[n + 1].Value = origen?[f].Modificado ?? Ahora();
                if (origen is not null) parametros[n + 2].Value = origen[f].Id;
                cmd.ExecuteNonQuery();
            }
        }

        /// Valor normalizado → lo que se escribe en SQLite (cifrado si la columna lo es).
        private object Guardable(DefinicionColumna col, object? valor)
        {
            if (valor is null) return DBNull.Value;
            if (col.Cifrada)
                return Sesion.Cifrar(Convert.ToString(valor, CultureInfo.InvariantCulture)!, Contexto(col));
            return valor;
        }

        // ───────────────────────── Abrir ─────────────────────────

        /// Abre la bóveda. Nunca lanza por contraseña incorrecta ni por archivo dañado:
        /// devuelve el error en el resultado.
        public static ResultadoApertura Abrir(string ruta, string contraseña)
        {
            var conexion = NuevaConexion(ruta, SqliteOpenMode.ReadWrite);
            SesionCifrado? sesion = null;

            ResultadoApertura Fallo(ErrorApertura error)
            {
                sesion?.Dispose();
                conexion.Dispose();
                return new ResultadoApertura(null, error);
            }

            byte[]? sal;
            string? verificador;
            try
            {
                conexion.Open();
                sal = LeerMeta(conexion, "sal") as byte[];
                verificador = LeerMeta(conexion, "verificador") as string;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 1 or 11 or 26)
            {
                // 1 = falta una tabla de Sello, 11 = archivo corrupto, 26 = no es una base de datos SQLite
                return Fallo(ErrorApertura.ArchivoNoValido);
            }
            catch
            {
                // Otros fallos (archivo bloqueado, permisos…): se liberan recursos y se dejan subir
                conexion.Dispose();
                throw;
            }

            if (sal is null || verificador is null)
                return Fallo(ErrorApertura.ArchivoNoValido);

            sesion = new SesionCifrado(contraseña, sal);
            if (!VerificadorCorrecto(sesion, verificador))
                return Fallo(ErrorApertura.ContraseñaIncorrecta);

            var bd = new BaseDatos(ruta, conexion, sesion);
            try
            {
                bd.Migrar();
                bd.DispositivoId = (string)LeerMeta(conexion, "dispositivo_id")!;
                bd.Columnas = CargarColumnas(conexion);
                ActivarWal(conexion);
            }
            catch (SqliteException)
            {
                bd.Dispose();
                return new ResultadoApertura(null, ErrorApertura.ArchivoNoValido);
            }

            // Una bóveda sin columnas de datos no se acepta
            if (!bd.Columnas.Any(c => !c.EsId))
            {
                bd.Dispose();
                return new ResultadoApertura(null, ErrorApertura.ArchivoNoValido);
            }

            // Si la sincronización está activada, su clave se deriva ahora (la contraseña no se guarda)
            if (new Ajustes(bd).SincronizacionActivada)
                bd.ClaveSync = DerivarClaveSync(contraseña);

            return new ResultadoApertura(bd, ErrorApertura.Ninguno);
        }

        /// AesGcm señala la clave incorrecta lanzando; aquí se traduce a un bool y no sale de este método.
        private static bool VerificadorCorrecto(SesionCifrado sesion, string verificador)
        {
            try
            {
                return CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(sesion.Descifrar(verificador, ContextoVerificador)),
                    Encoding.UTF8.GetBytes(TextoVerificador));
            }
            catch (CryptographicException) { return false; } // tag no coincide → contraseña incorrecta
            catch (FormatException) { return false; }        // verificador no es base64 válido
        }

        /// Comprueba una contraseña contra la bóveda abierta (sin cambiar nada).
        public bool ContraseñaCorrecta(string contraseña)
        {
            if (LeerMeta(Conexion, "sal") is not byte[] sal || LeerMeta(Conexion, "verificador") is not string verificador)
                return false;
            using var prueba = new SesionCifrado(contraseña, sal);
            return VerificadorCorrecto(prueba, verificador);
        }

        private static List<DefinicionColumna> CargarColumnas(SqliteConnection conexion)
        {
            var lista = new List<DefinicionColumna>();
            using var cmd = conexion.CreateCommand();
            cmd.CommandText = """
                SELECT nombre, nombre_sql, tipo, cifrada, obligatoria, unica, oculta, orden, auto_fecha
                FROM _columnas ORDER BY orden
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var tipo = Enum.TryParse<TipoColumna>(r.GetString(2), out var t) ? t : TipoColumna.Texto;
                var c = new DefinicionColumna(r.GetString(0), tipo)
                {
                    NombreSql = r.GetString(1),
                    Orden = r.GetInt32(7)
                };
                c.Cifrada = r.GetBoolean(3);
                c.Obligatoria = r.GetBoolean(4);
                c.Unica = r.GetBoolean(5);
                c.Oculta = r.GetBoolean(6);
                c.AutoFecha = r.GetBoolean(8);
                lista.Add(c);
            }
            return lista;
        }

        public void RecargarColumnas() => Columnas = CargarColumnas(Conexion);

        /// Otra conexión al mismo archivo con la misma clave (para la sincronización, que va en otro hilo).
        public BaseDatos CrearConexionAdicional()
        {
            var conexion = NuevaConexion(_ruta, SqliteOpenMode.ReadWrite);
            conexion.Open();
            return new BaseDatos(_ruta, conexion, Sesion, poseeSesion: false)
            {
                Columnas = CargarColumnas(conexion),
                ClaveSync = ClaveSync,
                DispositivoId = DispositivoId
            };
        }

        // ───────────────────────── Entradas ─────────────────────────

        private string SqlSelectRegistros(string? filtro = null)
        {
            var cols = Columnas;
            string rowid = ColumnaRowId(cols);
            var colsDatos = cols.Where(c => !c.EsId);
            return $"SELECT {rowid}, _uuid, _modificado{string.Concat(colsDatos.Select(c => ", " + c.NombreSql))} " +
                   $"FROM registros {filtro} ORDER BY {rowid}";
        }

        private Registro LeerFila(SqliteDataReader r)
        {
            var cols = Columnas;
            long id = r.GetInt64(0);
            var valores = new object?[cols.Count];
            int j = 3;
            for (int i = 0; i < cols.Count; i++)
            {
                if (cols[i].EsId) { valores[i] = id; continue; }
                valores[i] = LeerValor(cols[i], r.GetValue(j++));
            }
            return new Registro(id, r.GetString(1), r.GetString(2), valores);
        }

        public List<Registro> LeerRegistros()
        {
            using var cmd = Conexion.CreateCommand();
            cmd.CommandText = SqlSelectRegistros();
            var lista = new List<Registro>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) lista.Add(LeerFila(r));
            return lista;
        }

        public Registro? LeerRegistro(long id)
        {
            using var cmd = Conexion.CreateCommand();
            cmd.CommandText = SqlSelectRegistros($"WHERE {ColumnaRowId(Columnas)} = $id");
            cmd.Parameters.AddWithValue("$id", id);
            using var r = cmd.ExecuteReader();
            return r.Read() ? LeerFila(r) : null;
        }

        private object? LeerValor(DefinicionColumna col, object bruto)
        {
            if (bruto is DBNull) return null;
            if (!col.Cifrada) return bruto;

            string texto;
            try
            {
                texto = Sesion.Descifrar((string)bruto, Contexto(col));
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or InvalidCastException)
            {
                return NoDescifrable;
            }
            return ImportadorCsv.TryNormalizar(col.Tipo, texto, out var valor, out _) ? valor : texto;
        }

        /// Comprueba tipos y obligatorias de una entrada sin guardarla (la unicidad la comprueba SQLite al insertar).
        public List<string> ValidarEntrada(IReadOnlyList<string?> brutos) => ValidarEntrada(brutos, out _, out _);

        private List<string> ValidarEntrada(IReadOnlyList<string?> brutos,
                                            out List<DefinicionColumna> colsDatos, out List<object?> valores)
        {
            var errores = new List<string>();
            colsDatos = new List<DefinicionColumna>();
            valores = new List<object?>();

            for (int i = 0; i < Columnas.Count; i++)
            {
                var col = Columnas[i];
                if (col.EsId) continue;
                if (!ImportadorCsv.TryNormalizar(col.Tipo, brutos[i], out var valor, out var error))
                    errores.Add($"{col.Nombre}: {error}");
                else if (valor is null && col.AutoFecha)
                    valor = Hoy();
                else if (valor is null && col.Obligatoria)
                    errores.Add($"{col.Nombre}: es obligatoria");
                colsDatos.Add(col);
                valores.Add(valor);
            }
            return errores;
        }

        /// Añade una entrada. <paramref name="brutos"/> va en paralelo a <see cref="Columnas"/> (el ID se ignora).
        /// Devuelve la lista de errores; vacía si se guardó.
        public List<string> Insertar(IReadOnlyList<string?> brutos)
        {
            var errores = ValidarEntrada(brutos, out var colsDatos, out var valores);
            if (errores.Count > 0) return errores;

            using var cmd = Conexion.CreateCommand();
            cmd.CommandText =
                $"INSERT INTO registros ({string.Join(", ", colsDatos.Select(c => c.NombreSql))}, _uuid, _modificado) " +
                $"VALUES ({string.Join(", ", colsDatos.Select((_, i) => "$p" + i))}, $uuid, $mod)";
            for (int i = 0; i < colsDatos.Count; i++)
                cmd.Parameters.AddWithValue("$p" + i, Guardable(colsDatos[i], valores[i]));
            cmd.Parameters.AddWithValue("$uuid", NuevoUuid());
            cmd.Parameters.AddWithValue("$mod", Ahora());

            try
            {
                cmd.ExecuteNonQuery();
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19) // restricción (UNIQUE / NOT NULL)
            {
                var col = colsDatos.FirstOrDefault(c => ex.Message.Contains("registros." + c.NombreSql + "'") ||
                                                        ex.Message.TrimEnd('.').EndsWith("registros." + c.NombreSql));
                errores.Add(col is null
                    ? "La entrada no cumple las reglas de la base de datos."
                    : $"{col.Nombre}: ya existe una entrada con ese valor y debe ser único");
            }
            return errores;
        }

        /// ID que recibirá la próxima entrada (AUTOINCREMENT nunca reutiliza números de entradas borradas).
        public long ProximoId()
        {
            using var cmd = Conexion.CreateCommand();
            cmd.CommandText = $"""
                SELECT MAX(
                    IFNULL((SELECT seq FROM sqlite_sequence WHERE name = 'registros'), 0),
                    IFNULL((SELECT MAX({ColumnaRowId(Columnas)}) FROM registros), 0)) + 1
                """;
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        /// Cambia el valor de una celda y la fecha de modificación de la entrada. Si la columna es cifrada,
        /// también pone la fecha de hoy en las columnas Fecha con "Auto". Devuelve los errores (vacío si se guardó).
        public List<string> ActualizarCelda(long id, int indiceColumna, string? bruto)
        {
            var errores = new List<string>();
            var col = Columnas[indiceColumna];

            if (col.EsId)
            {
                errores.Add("El ID no se puede editar.");
                return errores;
            }
            if (!ImportadorCsv.TryNormalizar(col.Tipo, bruto, out var valor, out var error))
            {
                errores.Add($"{col.Nombre}: {error}");
                return errores;
            }
            if (valor is null && col.Obligatoria)
            {
                errores.Add($"{col.Nombre}: es obligatoria");
                return errores;
            }

            var asignaciones = new List<string> { $"{col.NombreSql} = $v", "_modificado = $mod" };
            using var cmd = Conexion.CreateCommand();
            cmd.Parameters.AddWithValue("$v", Guardable(col, valor));
            cmd.Parameters.AddWithValue("$mod", Ahora());
            cmd.Parameters.AddWithValue("$id", id);

            if (col.Cifrada)
            {
                int k = 0;
                foreach (var fecha in Columnas.Where(c => c.AutoFecha && c != col))
                {
                    asignaciones.Add($"{fecha.NombreSql} = $f{k}");
                    cmd.Parameters.AddWithValue("$f" + k, Guardable(fecha, Hoy()));
                    k++;
                }
            }

            cmd.CommandText = $"UPDATE registros SET {string.Join(", ", asignaciones)} WHERE {ColumnaRowId(Columnas)} = $id";
            try
            {
                if (cmd.ExecuteNonQuery() == 0) errores.Add("La entrada ya no existe.");
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                errores.Add($"{col.Nombre}: ya existe una entrada con ese valor y debe ser único");
            }
            return errores;
        }

        public bool Borrar(long id)
        {
            using var cmd = Conexion.CreateCommand();
            cmd.CommandText = $"DELETE FROM registros WHERE {ColumnaRowId(Columnas)} = $id";
            cmd.Parameters.AddWithValue("$id", id);
            return cmd.ExecuteNonQuery() == 1;
        }

        // ───────────────────────── Estructura ─────────────────────────

        /// Copias de las columnas para editarlas; IndiceCsv apunta a la columna actual de la que salen.
        public List<DefinicionColumna> ColumnasParaEditar() =>
            Columnas.Select((c, i) =>
            {
                var copia = c.Clonar();
                copia.IndiceCsv = i;
                return copia;
            }).ToList();

        /// Las entradas actuales como texto, en el mismo formato que un CSV importado,
        /// para convertirlas a una estructura nueva (y previsualizarla).
        public DatosCsv ComoDatos(out List<long> ids)
        {
            var datos = ComoDatos(out List<Registro> registros);
            ids = registros.Select(r => r.Id).ToList();
            return datos;
        }

        private DatosCsv ComoDatos(out List<Registro> registros)
        {
            var cols = Columnas;
            registros = LeerRegistros();
            return new DatosCsv
            {
                NombreArchivo = "entradas actuales",
                Cabecera = cols.Select(c => c.Nombre).ToArray(),
                Filas = registros.Select(r =>
                    cols.Select((c, i) => ImportadorCsv.ATexto(c.Tipo, r.Valores[i]) ?? "").ToArray()).ToList()
            };
        }

        /// Reescribe la tabla con la estructura nueva convirtiendo todas las entradas.
        /// Si algún valor no se puede convertir, no se cambia nada y se devuelven los errores.
        public List<string> ModificarEstructura(IReadOnlyList<DefinicionColumna> nuevas)
        {
            var errores = ValidarColumnas(nuevas);
            if (errores.Count > 0) return errores;

            var datos = ComoDatos(out List<Registro> registros);
            var cols = nuevas.Select(c => c.Clonar()).ToList();

            var erroresDatos = ImportadorCsv.Validar(cols, datos);
            if (erroresDatos.Count > 0)
            {
                errores.AddRange(erroresDatos.Take(5).Select(e => e.Texto(cols)));
                if (erroresDatos.Count > 5)
                    errores.Add($"… y {erroresDatos.Count - 5} error(es) más. Usa Previsualizar para verlos.");
                return errores;
            }

            // Las columnas existentes conservan su nombre SQL; las nuevas reciben uno libre
            var existentes = Columnas.Select(c => c.NombreSql).ToHashSet();
            int siguiente = Columnas.Select(c => int.TryParse(c.NombreSql.AsSpan(1), out int n) ? n : 0)
                                    .DefaultIfEmpty(0).Max() + 1;
            var asignados = new HashSet<string>();
            for (int i = 0; i < cols.Count; i++)
            {
                cols[i].Orden = i;
                if (!existentes.Contains(cols[i].NombreSql) || !asignados.Add(cols[i].NombreSql))
                {
                    cols[i].NombreSql = $"c{siguiente++}";
                    asignados.Add(cols[i].NombreSql);
                }
            }

            try
            {
                using var tx = Conexion.BeginTransaction();
                Ejecutar(Conexion, tx, "DROP TABLE IF EXISTS registros_nuevo;");
                Ejecutar(Conexion, tx, SqlCrearRegistros(cols, "registros_nuevo"));
                InsertarFilas(tx, "registros_nuevo", cols, datos, registros);
                Ejecutar(Conexion, tx, """
                    DROP TABLE registros;
                    ALTER TABLE registros_nuevo RENAME TO registros;
                    DELETE FROM _columnas;
                    """);
                InsertarDefiniciones(Conexion, tx, cols);
                tx.Commit();
            }
            catch (Exception ex) when (ex is SqliteException or InvalidDataException)
            {
                return new List<string> { "No se pudieron aplicar los cambios; la base de datos no se ha modificado. " + ex.Message };
            }

            foreach (var c in cols) c.IndiceCsv = null;
            Columnas = cols;
            return errores;
        }

        // ───────────────────────── Sincronización ─────────────────────────

        /// Resumen de la estructura: dos dispositivos solo sincronizan si coincide (mismas columnas, en el mismo orden).
        public string HuellaEstructura()
        {
            var texto = string.Join("|", Columnas.Select(c =>
                $"{(c.EsId ? "#id" : c.Nombre.Trim().ToLowerInvariant())}:{c.Tipo}:{(c.Cifrada ? 1 : 0)}"));
            return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(texto)));
        }

        public EstadoSync Estado(string dispositivoPar)
        {
            var cols = Columnas;
            return new EstadoSync
            {
                Secuencia = ProximoId() - 1,
                LineaBase = LineaBase(dispositivoPar),
                Entradas = LeerRegistros().Select(r => new EntradaSync
                {
                    Id = r.Id,
                    Uuid = r.Uuid,
                    Modificado = r.Modificado,
                    Valores = cols.Select((c, i) => c.EsId ? null : ImportadorCsv.ATexto(c.Tipo, r.Valores[i])).ToArray()
                }).ToList()
            };
        }

        /// Aplica operaciones de sincronización en una transacción. Cada operación que no se permite
        /// (según <paramref name="opciones"/>) o que falla se cuenta como rechazada y no detiene las demás.
        public ResultadoAplicar Aplicar(IReadOnlyList<OperacionSync> operaciones, OpcionesSync opciones, long secuenciaFinal)
        {
            var res = new ResultadoAplicar();
            var cols = Columnas;
            var indicesDatos = Enumerable.Range(0, cols.Count).Where(i => !cols[i].EsId).ToList();
            string rid = ColumnaRowId(cols);
            string equipo = Environment.MachineName;

            using var tx = Conexion.BeginTransaction();
            foreach (var op in operaciones.OrderBy(o => o.Tipo))
            {
                string? motivo = op.Tipo switch
                {
                    TipoOperacion.Insertar when !opciones.Añadir => "añadir entradas está desactivado",
                    TipoOperacion.Borrar when !opciones.Borrar => "borrar entradas está desactivado",
                    TipoOperacion.Actualizar when !opciones.Modificar => "modificar entradas está desactivado",
                    _ => null
                };
                if (motivo is not null)
                {
                    res.Rechazadas++;
                    res.Errores.Add($"Entrada {op.Id}: {motivo} en {equipo}");
                    continue;
                }

                try
                {
                    using var cmd = Conexion.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.Parameters.AddWithValue("$id", op.Id);
                    cmd.Parameters.AddWithValue("$u", op.Uuid);

                    void Valores(EntradaSync e)
                    {
                        if (e.Valores.Length != cols.Count) throw new InvalidDataException("La entrada no tiene las mismas columnas.");
                        foreach (int i in indicesDatos)
                        {
                            if (!ImportadorCsv.TryNormalizar(cols[i].Tipo, e.Valores[i], out var v, out var err))
                                throw new InvalidDataException($"{cols[i].Nombre}: {err}");
                            cmd.Parameters.AddWithValue("$c" + i, Guardable(cols[i], v));
                        }
                        cmd.Parameters.AddWithValue("$mod", e.Modificado);
                    }

                    switch (op.Tipo)
                    {
                        case TipoOperacion.Renumerar:
                            cmd.CommandText = $"UPDATE registros SET {rid} = $n WHERE {rid} = $id AND _uuid = $u";
                            cmd.Parameters.AddWithValue("$n", op.NuevoId);
                            break;
                        case TipoOperacion.Borrar:
                            cmd.CommandText = $"DELETE FROM registros WHERE {rid} = $id AND _uuid = $u";
                            break;
                        case TipoOperacion.Actualizar:
                            Valores(op.Entrada ?? throw new InvalidDataException("Falta la entrada."));
                            cmd.CommandText = $"UPDATE registros SET {string.Concat(indicesDatos.Select(i => $"{cols[i].NombreSql} = $c{i}, "))}" +
                                              $"_modificado = $mod WHERE {rid} = $id AND _uuid = $u";
                            break;
                        case TipoOperacion.Insertar:
                            Valores(op.Entrada ?? throw new InvalidDataException("Falta la entrada."));
                            cmd.CommandText = $"INSERT INTO registros ({rid}, _uuid, _modificado" +
                                              $"{string.Concat(indicesDatos.Select(i => ", " + cols[i].NombreSql))}) " +
                                              $"VALUES ($id, $u, $mod{string.Concat(indicesDatos.Select(i => ", $c" + i))})";
                            break;
                    }

                    if (cmd.ExecuteNonQuery() == 0)
                    {
                        res.Rechazadas++;
                        res.Errores.Add($"Entrada {op.Id}: ya no existe en {equipo}.");
                    }
                    else res.Aplicadas++;
                }
                catch (SqliteException ex)
                {
                    res.Rechazadas++;
                    res.Errores.Add(ex.SqliteErrorCode == 19
                        ? $"Entrada {op.Id}: choca con otra entrada en {equipo} (ID o valor único repetido)."
                        : $"Entrada {op.Id}: {ex.Message}");
                }
                catch (InvalidDataException ex)
                {
                    res.Rechazadas++;
                    res.Errores.Add($"Entrada {op.Id}: {ex.Message}");
                }
            }

            // Ninguno de los dos lados volverá a usar IDs por debajo de la secuencia común
            using (var cmd = Conexion.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    UPDATE sqlite_sequence SET seq = MAX(seq, $s) WHERE name = 'registros';
                    INSERT INTO sqlite_sequence (name, seq)
                        SELECT 'registros', $s WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name = 'registros');
                    """;
                cmd.Parameters.AddWithValue("$s", secuenciaFinal);
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
            return res;
        }

        public long LineaBase(string dispositivo)
        {
            using var cmd = Conexion.CreateCommand();
            cmd.CommandText = "SELECT linea_base FROM _pares WHERE dispositivo = $d";
            cmd.Parameters.AddWithValue("$d", dispositivo);
            return cmd.ExecuteScalar() is long l ? l : 0;
        }

        /// Registra una sincronización con otro dispositivo. La línea base solo cambia si se indica.
        public void GuardarPar(string dispositivo, string nombre, long? lineaBase)
        {
            using var cmd = Conexion.CreateCommand();
            cmd.CommandText = """
                INSERT INTO _pares (dispositivo, nombre, linea_base, ultima) VALUES ($d, $n, IFNULL($l, 0), $u)
                ON CONFLICT(dispositivo) DO UPDATE SET nombre = $n, ultima = $u, linea_base = IFNULL($l, linea_base)
                """;
            cmd.Parameters.AddWithValue("$d", dispositivo);
            cmd.Parameters.AddWithValue("$n", nombre);
            cmd.Parameters.AddWithValue("$l", (object?)lineaBase ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$u", Ahora());
            cmd.ExecuteNonQuery();
        }

        public List<ParSync> Pares()
        {
            var lista = new List<ParSync>();
            using var cmd = Conexion.CreateCommand();
            cmd.CommandText = "SELECT dispositivo, nombre, linea_base, ultima FROM _pares ORDER BY ultima DESC";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                lista.Add(new ParSync(r.GetString(0), r.GetString(1), r.GetInt64(2), r.IsDBNull(3) ? null : r.GetString(3)));
            return lista;
        }

        private static byte[] DerivarClaveSync(string contraseña) =>
            Rfc2898DeriveBytes.Pbkdf2(contraseña, SalSincronizacion, SesionCifrado.Iteraciones, HashAlgorithmName.SHA256, 32);

        /// Prepara la clave de sincronización (al activarla). Devuelve false si la contraseña no es la maestra.
        public bool PrepararClaveSync(string contraseña)
        {
            if (!ContraseñaCorrecta(contraseña)) return false;
            ClaveSync = DerivarClaveSync(contraseña);
            return true;
        }

        public void OlvidarClaveSync()
        {
            if (ClaveSync is not null) CryptographicOperations.ZeroMemory(ClaveSync);
            ClaveSync = null;
        }

        // ───────────────────────── Ajustes y confianza ─────────────────────────

        public string? Ajuste(string clave)
        {
            using var cmd = Conexion.CreateCommand();
            cmd.CommandText = "SELECT valor FROM _ajustes WHERE clave = $k";
            cmd.Parameters.AddWithValue("$k", clave);
            return cmd.ExecuteScalar() as string;
        }

        public void GuardarAjuste(string clave, string valor)
        {
            using var cmd = Conexion.CreateCommand();
            cmd.CommandText = "INSERT INTO _ajustes (clave, valor) VALUES ($k, $v) ON CONFLICT(clave) DO UPDATE SET valor = $v";
            cmd.Parameters.AddWithValue("$k", clave);
            cmd.Parameters.AddWithValue("$v", valor);
            cmd.ExecuteNonQuery();
        }

        private static object Nulo(string? s) => string.IsNullOrWhiteSpace(s) ? DBNull.Value : s.Trim();
        private static string? Texto(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

        public List<RedConfiable> RedesConfiables()
        {
            var lista = new List<RedConfiable>();
            using var cmd = Conexion.CreateCommand();
            cmd.CommandText = "SELECT id, ssid, mac FROM _redes ORDER BY id";
            using var r = cmd.ExecuteReader();
            while (r.Read()) lista.Add(new RedConfiable(r.GetInt64(0), Texto(r, 1), Texto(r, 2)));
            return lista;
        }

        public void AñadirRed(string? ssid, string? mac)
        {
            using var cmd = Conexion.CreateCommand();
            cmd.CommandText = "INSERT INTO _redes (ssid, mac) VALUES ($s, $m)";
            cmd.Parameters.AddWithValue("$s", Nulo(ssid));
            cmd.Parameters.AddWithValue("$m", Nulo(Red.NormalizarMac(mac)));
            cmd.ExecuteNonQuery();
        }

        public void BorrarRed(long id)
        {
            using var cmd = Conexion.CreateCommand();
            cmd.CommandText = "DELETE FROM _redes WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }

        public List<DispositivoConfiable> DispositivosConfiables()
        {
            var lista = new List<DispositivoConfiable>();
            using var cmd = Conexion.CreateCommand();
            cmd.CommandText = "SELECT id, nombre, ssid, mac, ip FROM _dispositivos ORDER BY id";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                lista.Add(new DispositivoConfiable(r.GetInt64(0), r.GetString(1), Texto(r, 2), Texto(r, 3), Texto(r, 4)));
            return lista;
        }

        public void AñadirDispositivo(string nombre, string? ssid, string? mac, string? ip)
        {
            using var cmd = Conexion.CreateCommand();
            cmd.CommandText = "INSERT INTO _dispositivos (nombre, ssid, mac, ip) VALUES ($n, $s, $m, $i)";
            cmd.Parameters.AddWithValue("$n", string.IsNullOrWhiteSpace(nombre) ? "Dispositivo" : nombre.Trim());
            cmd.Parameters.AddWithValue("$s", Nulo(ssid));
            cmd.Parameters.AddWithValue("$m", Nulo(Red.NormalizarMac(mac)));
            cmd.Parameters.AddWithValue("$i", Nulo(ip));
            cmd.ExecuteNonQuery();
        }

        public void BorrarDispositivo(long id)
        {
            using var cmd = Conexion.CreateCommand();
            cmd.CommandText = "DELETE FROM _dispositivos WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }

        // ───────────────────────── Contraseña maestra ─────────────────────────

        /// Cambia la contraseña maestra: nueva sal, se vuelven a cifrar todas las celdas cifradas y el verificador.
        public List<string> CambiarContraseña(string actual, string nueva)
        {
            if (!ContraseñaCorrecta(actual)) return new List<string> { "La contraseña actual no es correcta." };
            if (string.IsNullOrEmpty(nueva)) return new List<string> { "La nueva contraseña no puede estar vacía." };

            byte[] sal = SesionCifrado.NuevaSal();
            var nuevaSesion = new SesionCifrado(nueva, sal);
            string rid = ColumnaRowId(Columnas);

            try
            {
                using var tx = Conexion.BeginTransaction();
                foreach (var col in Columnas.Where(c => c.Cifrada))
                {
                    var celdas = new List<(long id, string valor)>();
                    using (var cmd = Conexion.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = $"SELECT {rid}, {col.NombreSql} FROM registros WHERE {col.NombreSql} IS NOT NULL";
                        using var r = cmd.ExecuteReader();
                        while (r.Read()) celdas.Add((r.GetInt64(0), r.GetString(1)));
                    }
                    using (var cmd = Conexion.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = $"UPDATE registros SET {col.NombreSql} = $v WHERE {rid} = $id";
                        var pv = cmd.Parameters.Add("$v", SqliteType.Text);
                        var pid = cmd.Parameters.Add("$id", SqliteType.Integer);
                        foreach (var (id, valor) in celdas)
                        {
                            string plano = Sesion.Descifrar(valor, Contexto(col));
                            pv.Value = nuevaSesion.Cifrar(plano, Contexto(col));
                            pid.Value = id;
                            cmd.ExecuteNonQuery();
                        }
                    }
                }
                GuardarMeta(Conexion, tx, "sal", sal);
                GuardarMeta(Conexion, tx, "verificador", nuevaSesion.Cifrar(TextoVerificador, ContextoVerificador));
                tx.Commit();
            }
            catch (Exception ex) when (ex is SqliteException or CryptographicException or FormatException)
            {
                nuevaSesion.Dispose();
                return new List<string> { "No se pudo cambiar la contraseña; no se ha modificado nada. " + ex.Message };
            }

            if (_poseeSesion) Sesion.Dispose();
            Sesion = nuevaSesion;
            if (ClaveSync is not null)
            {
                OlvidarClaveSync();
                ClaveSync = DerivarClaveSync(nueva);
            }
            return new List<string>();
        }

        // ───────────────────────── Cifrado de celdas ─────────────────────────

        private static string Contexto(DefinicionColumna c) => "registros:" + c.NombreSql;

        // ───────────────────────── Utilidades ─────────────────────────

        private static void Ejecutar(SqliteConnection con, SqliteTransaction? tx, string sql)
        {
            using var cmd = con.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        private static void GuardarMeta(SqliteConnection con, SqliteTransaction tx, string clave, object valor)
        {
            using var cmd = con.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO _meta (clave, valor) VALUES ($k, $v) ON CONFLICT(clave) DO UPDATE SET valor = $v";
            cmd.Parameters.AddWithValue("$k", clave);
            cmd.Parameters.AddWithValue("$v", valor);
            cmd.ExecuteNonQuery();
        }

        private static object? LeerMeta(SqliteConnection con, string clave, SqliteTransaction? tx = null)
        {
            using var cmd = con.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT valor FROM _meta WHERE clave = $k";
            cmd.Parameters.AddWithValue("$k", clave);
            var v = cmd.ExecuteScalar();
            return v is DBNull ? null : v;
        }

        public void Dispose()
        {
            Conexion.Dispose();
            if (_poseeSesion)
            {
                Sesion.Dispose();
                OlvidarClaveSync();
            }
        }
    }
}
