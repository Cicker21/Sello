using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Sello
{
    public sealed class DatosCsv
    {
        public string NombreArchivo { get; init; } = "";
        public string[] Cabecera { get; init; } = Array.Empty<string>();
        public List<string[]> Filas { get; init; } = new();

        public string Valor(int fila, int columna)
        {
            var f = Filas[fila];
            return columna < f.Length ? f[columna] : "";
        }
    }

    public sealed record ErrorCelda(int Fila, int Columna, string Mensaje)
    {
        /// Fila = -1 cuando el error afecta a la columna entera.
        public string Texto(IReadOnlyList<DefinicionColumna> columnas) =>
            Fila < 0
                ? $"{columnas[Columna].Nombre}: {Mensaje}"
                : $"Fila {Fila + 1}, {columnas[Columna].Nombre}: {Mensaje}";
    }

    public static partial class ImportadorCsv
    {
        private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");
        private static readonly string[] SiValores = { "sí", "si", "s", "yes", "y", "true", "verdadero", "x" };
        private static readonly string[] NoValores = { "no", "n", "false", "falso" };

        [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
        private static partial Regex RegexEmail();

        [GeneratedRegex(@"^\+?[\d\s\-().]{6,24}$")]
        private static partial Regex RegexTelefono();

        [GeneratedRegex(@"^((25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)$")]
        private static partial Regex RegexIpv4();

        /// Etiquetas de 1-63 caracteres (letras, dígitos, guiones no en los extremos) y TLD de letras o punycode.
        [GeneratedRegex(@"^(?=.{1,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+([a-z]{2,63}|xn--[a-z0-9-]{1,59})$", RegexOptions.IgnoreCase)]
        private static partial Regex RegexDominio();

        // ───────────────────────── Lectura ─────────────────────────

        public static DatosCsv Leer(string ruta)
        {
            string texto = File.ReadAllText(ruta, Encoding.UTF8); // respeta BOM si lo hay
            char sep = DetectarSeparador(texto);
            var filas = Parsear(texto, sep);

            // Quitar filas totalmente vacías (p. ej. salto de línea final)
            filas.RemoveAll(f => f.All(string.IsNullOrWhiteSpace));

            if (filas.Count == 0)
                throw new InvalidDataException("El CSV está vacío.");

            string[] cabecera = NormalizarCabecera(filas[0]);
            filas.RemoveAt(0);

            return new DatosCsv
            {
                NombreArchivo = Path.GetFileName(ruta),
                Cabecera = cabecera,
                Filas = filas
            };
        }

        private static char DetectarSeparador(string texto)
        {
            int coma = 0, puntoComa = 0, tab = 0;
            bool enComillas = false;
            foreach (char c in texto)
            {
                if (c == '"') enComillas = !enComillas;
                else if (!enComillas)
                {
                    if (c == '\n' || c == '\r') break;
                    if (c == ',') coma++;
                    else if (c == ';') puntoComa++;
                    else if (c == '\t') tab++;
                }
            }
            if (tab > coma && tab > puntoComa) return '\t';
            return puntoComa > coma ? ';' : ',';
        }

        /// Parser RFC 4180: comillas, "" escapado y saltos de línea dentro de comillas.
        private static List<string[]> Parsear(string texto, char sep)
        {
            var filas = new List<string[]>();
            var fila = new List<string>();
            var campo = new StringBuilder();
            bool enComillas = false;

            for (int i = 0; i < texto.Length; i++)
            {
                char c = texto[i];

                if (enComillas)
                {
                    if (c == '"')
                    {
                        if (i + 1 < texto.Length && texto[i + 1] == '"')
                        {
                            campo.Append('"');
                            i++;
                        }
                        else enComillas = false;
                    }
                    else campo.Append(c);
                    continue;
                }

                if (c == '"') enComillas = true;
                else if (c == sep)
                {
                    fila.Add(campo.ToString());
                    campo.Clear();
                }
                else if (c == '\r' || c == '\n')
                {
                    if (c == '\r' && i + 1 < texto.Length && texto[i + 1] == '\n') i++;
                    fila.Add(campo.ToString());
                    campo.Clear();
                    filas.Add(fila.ToArray());
                    fila.Clear();
                }
                else campo.Append(c);
            }

            if (campo.Length > 0 || fila.Count > 0)
            {
                fila.Add(campo.ToString());
                filas.Add(fila.ToArray());
            }

            return filas;
        }

        private static string[] NormalizarCabecera(string[] cabecera)
        {
            var usados = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var resultado = new string[cabecera.Length];
            for (int i = 0; i < cabecera.Length; i++)
            {
                string nombre = cabecera[i].Trim();
                if (nombre.Length == 0) nombre = $"Columna {i + 1}";
                if (nombre.Equals("id", StringComparison.OrdinalIgnoreCase)) nombre = "ID (CSV)";

                string candidato = nombre;
                for (int n = 2; !usados.Add(candidato); n++) candidato = $"{nombre} {n}";
                resultado[i] = candidato;
            }
            return resultado;
        }

        // ───────────────────────── Columnas ─────────────────────────

        /// Genera las columnas a partir del CSV: un ID al principio y una por cada columna del CSV.
        public static List<DefinicionColumna> GenerarColumnas(DatosCsv datos)
        {
            var columnas = new List<DefinicionColumna> { new("ID", TipoColumna.Id) };
            for (int c = 0; c < datos.Cabecera.Length; c++)
            {
                string nombre = datos.Cabecera[c];
                var valores = datos.Filas.Select(f => c < f.Length ? f[c] : "")
                                         .Where(v => !string.IsNullOrWhiteSpace(v))
                                         .ToList();
                columnas.Add(new DefinicionColumna(nombre, InferirTipo(nombre, valores)) { IndiceCsv = c });
            }
            return columnas;
        }

        private static TipoColumna InferirTipo(string cabecera, List<string> valores)
        {
            string h = cabecera.ToLowerInvariant();
            if (h.Contains("password") || h.Contains("contraseña") || h.Contains("contrasena") ||
                h.Contains("clave") || h.Contains("pass") || h.Contains("pwd"))
                return TipoColumna.Contraseña;

            if (valores.Count == 0) return TipoColumna.Texto;

            if (valores.Any(v => v.Contains('\n') || v.Length > 200)) return TipoColumna.TextoLargo;
            if (valores.All(v => RegexEmail().IsMatch(v.Trim()))) return TipoColumna.Email;
            if (valores.All(v => EsUrl(v.Trim()))) return TipoColumna.Url;
            if (valores.All(v => ParsearSiNo(v) is not null) && !valores.All(v => v.Trim() is "0" or "1"))
                return TipoColumna.SiNo;

            bool cabeceraTelefono = h.Contains("tel") || h.Contains("phone") || h.Contains("móvil") || h.Contains("movil");
            if (cabeceraTelefono && valores.All(v => RegexTelefono().IsMatch(v.Trim()))) return TipoColumna.Telefono;

            if (valores.All(v => ParsearNumero(v) is not null)) return TipoColumna.Numero;
            if (valores.All(v => (v.Contains('/') || v.Contains('-')) && ParsearFecha(v) is not null))
                return TipoColumna.Fecha;
            if (valores.All(v => v.Trim().StartsWith('+') && RegexTelefono().IsMatch(v.Trim())))
                return TipoColumna.Telefono;

            return TipoColumna.Texto;
        }

        // ───────────────────────── Conversión ─────────────────────────

        /// Convierte el texto del CSV al valor que se guardará en SQLite (sin cifrar).
        /// Vacío → null. Devuelve false con un mensaje si el valor no encaja en el tipo.
        public static bool TryNormalizar(TipoColumna tipo, string? bruto, out object? valor, out string? error)
        {
            valor = null;
            error = null;
            if (string.IsNullOrWhiteSpace(bruto)) return true;

            string v = bruto.Trim();
            switch (tipo)
            {
                case TipoColumna.Numero:
                    if (ParsearNumero(v) is double d) { valor = d; return true; }
                    error = $"'{v}' no es un número";
                    return false;

                case TipoColumna.Fecha:
                    if (ParsearFecha(v) is DateTime f)
                    {
                        valor = f.TimeOfDay == TimeSpan.Zero
                            ? f.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                            : f.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
                        return true;
                    }
                    error = $"'{v}' no es una fecha";
                    return false;

                case TipoColumna.SiNo:
                    if (ParsearSiNo(v) is bool b) { valor = b ? 1L : 0L; return true; }
                    error = $"'{v}' no es Sí/No";
                    return false;

                case TipoColumna.Email:
                    if (RegexEmail().IsMatch(v)) { valor = v; return true; }
                    error = $"'{v}' no es un email válido";
                    return false;

                case TipoColumna.Url:
                    if (EsUrl(v)) { valor = v; return true; }
                    error = $"'{v}' no es una URL ni una IP válida";
                    return false;

                case TipoColumna.Telefono:
                    if (RegexTelefono().IsMatch(v)) { valor = v; return true; }
                    error = $"'{v}' no es un teléfono válido";
                    return false;

                case TipoColumna.Contraseña:
                case TipoColumna.TextoLargo:
                    valor = bruto; // se conserva tal cual (espacios incluidos)
                    return true;

                default:
                    valor = v;
                    return true;
            }
        }

        /// Texto a mostrar para un valor ya normalizado.
        public static string Mostrar(TipoColumna tipo, object? valor)
        {
            if (valor is null) return "";
            switch (tipo)
            {
                case TipoColumna.Numero when valor is double d:
                    return d.ToString("G", CultureInfo.CurrentCulture);
                case TipoColumna.SiNo when valor is long l:
                    return l != 0 ? "Sí" : "No";
                case TipoColumna.Fecha when valor is string s &&
                     DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var f):
                    return f.TimeOfDay == TimeSpan.Zero
                        ? f.ToString("d", CultureInfo.CurrentCulture)
                        : f.ToString("g", CultureInfo.CurrentCulture);
                default:
                    return Convert.ToString(valor, CultureInfo.CurrentCulture) ?? "";
            }
        }

        /// Texto que, pasado de nuevo por <see cref="TryNormalizar"/>, recupera el valor
        /// (sirve para cambiar una columna de tipo o cifrarla).
        public static string? ATexto(TipoColumna tipo, object? valor) => valor switch
        {
            null => null,
            double d => d.ToString("R", CultureInfo.InvariantCulture),
            long l when tipo == TipoColumna.SiNo => l != 0 ? "Sí" : "No",
            _ => Convert.ToString(valor, CultureInfo.InvariantCulture)
        };

        private static double? ParsearNumero(string v)
        {
            v = v.Trim();
            if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;
            if (double.TryParse(v, NumberStyles.Number, Es, out d)) return d;
            return null;
        }

        private static DateTime? ParsearFecha(string v)
        {
            v = v.Trim();
            string[] formatos =
            {
                "yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm",
                "dd/MM/yyyy", "d/M/yyyy", "dd/MM/yyyy HH:mm", "dd/MM/yyyy HH:mm:ss", "dd-MM-yyyy"
            };
            if (DateTime.TryParseExact(v, formatos, CultureInfo.InvariantCulture, DateTimeStyles.None, out var f)) return f;
            if (DateTime.TryParse(v, Es, DateTimeStyles.None, out f)) return f;
            return null;
        }

        private static bool? ParsearSiNo(string v)
        {
            v = v.Trim().ToLowerInvariant();
            if (v == "1" || SiValores.Contains(v)) return true;
            if (v == "0" || NoValores.Contains(v)) return false;
            return null;
        }

        /// URL http(s), www.…, dominio o IP (con puerto/ruta opcionales).
        public static bool EsDireccionWeb(string v) => EsUrl(v.Trim());

        private static bool EsUrl(string v)
        {
            if (v.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && v.Length > 4 && !v.Contains(' '))
                return true;
            if (Uri.TryCreate(v, UriKind.Absolute, out var u) &&
                (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
                return true;
            return EsHostSinEsquema(v);
        }

        /// Dirección sin esquema, con puerto, ruta, ?consulta o #ancla opcionales:
        /// cloud.ejemplo.es · ejemplo.com:8080/panel · localhost:3000
        /// 192.168.1.10 · 10.0.0.1:8080 · 10.0.0.1/admin · ::1 · [fe80::1]:8443/panel
        private static bool EsHostSinEsquema(string v)
        {
            if (v.Length == 0 || v.Contains(' ')) return false;

            // IPv6 entre corchetes: [dirección] seguido opcionalmente de :puerto y/o /ruta
            if (v[0] == '[')
            {
                int cierre = v.IndexOf(']');
                if (cierre < 0 || !EsIpv6(v[1..cierre])) return false;
                return RestoValido(v[(cierre + 1)..]);
            }

            // IPv6 sin corchetes (sin puerto ni ruta)
            if (v.Count(ch => ch == ':') >= 2) return EsIpv6(v);

            int fin = v.IndexOfAny(new[] { ':', '/', '?', '#' });
            string host = fin < 0 ? v : v[..fin];
            bool hostValido =
                RegexIpv4().IsMatch(host) ||          // IPv4 estricta: "1.5" no cuenta como IP
                RegexDominio().IsMatch(host) ||       // dominio con TLD de letras: "1.5" tampoco
                host.Equals("localhost", StringComparison.OrdinalIgnoreCase);
            return hostValido && RestoValido(fin < 0 ? "" : v[fin..]);
        }

        private static bool EsIpv6(string v) =>
            System.Net.IPAddress.TryParse(v, out var ip) &&
            ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;

        /// Lo que va después de la dirección: nada, :puerto, /ruta, ?consulta, #ancla o combinaciones.
        private static bool RestoValido(string resto)
        {
            if (resto.Length == 0 || resto[0] is '/' or '?' or '#') return true;
            if (resto[0] != ':') return false;
            int barra = resto.IndexOfAny(new[] { '/', '?', '#' });
            string puerto = barra < 0 ? resto[1..] : resto[1..barra];
            return int.TryParse(puerto, NumberStyles.None, CultureInfo.InvariantCulture, out int p) && p is >= 1 and <= 65535;
        }

        // ───────────────────────── Validación ─────────────────────────

        /// Valida las filas del CSV contra las columnas actuales. Las columnas se indexan
        /// por su posición en <paramref name="columnas"/>.
        public static List<ErrorCelda> Validar(IReadOnlyList<DefinicionColumna> columnas, DatosCsv datos)
        {
            var errores = new List<ErrorCelda>();
            if (datos.Filas.Count == 0) return errores;

            for (int c = 0; c < columnas.Count; c++)
            {
                var col = columnas[c];
                if (col.EsId) continue;

                if (col.IndiceCsv is not int idx)
                {
                    if (col.Obligatoria)
                        errores.Add(new ErrorCelda(-1, c, "es obligatoria pero no tiene datos de origen"));
                    continue;
                }

                var vistos = col.Unica ? new HashSet<string>(StringComparer.Ordinal) : null;

                for (int f = 0; f < datos.Filas.Count; f++)
                {
                    string bruto = datos.Valor(f, idx);
                    if (!TryNormalizar(col.Tipo, bruto, out var valor, out var error))
                    {
                        errores.Add(new ErrorCelda(f, c, error!));
                        continue;
                    }
                    if (valor is null)
                    {
                        if (col.Obligatoria) errores.Add(new ErrorCelda(f, c, "está vacía y es obligatoria"));
                        continue;
                    }
                    if (vistos is not null)
                    {
                        string clave = Convert.ToString(valor, CultureInfo.InvariantCulture) ?? "";
                        if (!vistos.Add(clave)) errores.Add(new ErrorCelda(f, c, $"'{bruto.Trim()}' está repetido y debe ser único"));
                    }
                }
            }
            return errores;
        }
    }
}
