using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Sello
{
    // ───────────────────────── Datos que viajan ─────────────────────────

    /// Una entrada en formato de intercambio. Valores va en paralelo a las columnas (texto normalizable).
    public sealed class EntradaSync
    {
        public long Id { get; set; }
        public string Uuid { get; set; } = "";
        public string Modificado { get; set; } = "";
        public string?[] Valores { get; set; } = Array.Empty<string?>();

        public EntradaSync ConId(long id) => new() { Id = id, Uuid = Uuid, Modificado = Modificado, Valores = Valores };
    }

    public sealed class EstadoSync
    {
        public long Secuencia { get; set; }
        /// Último ID que ambos dispositivos tenían en común tras la última sincronización entre ellos.
        public long LineaBase { get; set; }
        public List<EntradaSync> Entradas { get; set; } = new();
    }

    /// El orden importa: se aplican en este orden (renumerar libera IDs antes de insertar).
    public enum TipoOperacion { Renumerar = 0, Borrar = 1, Actualizar = 2, Insertar = 3 }

    public sealed class OperacionSync
    {
        public TipoOperacion Tipo { get; set; }
        public long Id { get; set; }
        public long NuevoId { get; set; }
        public string Uuid { get; set; } = "";
        public EntradaSync? Entrada { get; set; }
    }

    /// Qué cambios acepta este dispositivo sobre sus propios datos.
    public sealed class OpcionesSync
    {
        public bool Añadir { get; set; } = true;
        public bool Borrar { get; set; } = true;
        public bool Modificar { get; set; } = true;
    }

    public sealed class ResultadoAplicar
    {
        public int Aplicadas { get; set; }
        public int Rechazadas { get; set; }
        public List<string> Errores { get; set; } = new();
    }

    public sealed class PlanSync
    {
        public List<OperacionSync> Local { get; } = new();
        public List<OperacionSync> Remoto { get; } = new();
        public long SecuenciaFinal { get; set; }
    }

    internal sealed class MensajeSync
    {
        public string Tipo { get; set; } = "";
        public int Version { get; set; }
        public string? Dispositivo { get; set; }
        public string? Nombre { get; set; }
        public string? Nonce { get; set; }
        public string? Huella { get; set; }
        public string? Prueba { get; set; }
        public string? Error { get; set; }
        public EstadoSync? Estado { get; set; }
        public List<OperacionSync>? Operaciones { get; set; }
        public long SecuenciaFinal { get; set; }
        public long? LineaBase { get; set; }
        public ResultadoAplicar? Resultado { get; set; }
    }

    [JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(MensajeSync))]
    internal sealed partial class ContextoJsonSync : JsonSerializerContext { }

    // ───────────────────────── Planificador ─────────────────────────

    /// Decide qué hay que hacer en cada lado. Identidad = ID (nunca se reutiliza);
    /// el UUID interno solo detecta colisiones (dos entradas nuevas con el mismo ID).
    public static class PlanificadorSync
    {
        public static PlanSync Planificar(EstadoSync local, EstadoSync remoto, long lineaBase)
        {
            var plan = new PlanSync();
            var l = local.Entradas.ToDictionary(e => e.Id);
            var r = remoto.Entradas.ToDictionary(e => e.Id);

            long maximo = new[] { local.Secuencia, remoto.Secuencia,
                                  l.Keys.DefaultIfEmpty(0).Max(), r.Keys.DefaultIfEmpty(0).Max() }.Max();
            long siguiente = maximo + 1;

            foreach (long id in l.Keys.Union(r.Keys).OrderBy(x => x))
            {
                l.TryGetValue(id, out var el);
                r.TryGetValue(id, out var er);

                if (el is not null && er is not null)
                {
                    if (el.Uuid == er.Uuid)
                    {
                        // Misma entrada: gana la versión más reciente
                        int cmp = Fecha(el.Modificado).CompareTo(Fecha(er.Modificado));
                        if (cmp > 0) plan.Remoto.Add(Op(TipoOperacion.Actualizar, el));
                        else if (cmp < 0) plan.Local.Add(Op(TipoOperacion.Actualizar, er));
                    }
                    else
                    {
                        // Colisión: se queda en este ID la de UUID menor (regla determinista); la otra pasa a un ID nuevo
                        bool mueveRemota = string.CompareOrdinal(el.Uuid, er.Uuid) < 0;
                        var queda = mueveRemota ? el : er;
                        var mueve = mueveRemota ? er : el;
                        long nuevo = siguiente++;
                        var ladoMueve = mueveRemota ? plan.Remoto : plan.Local;
                        var otroLado = mueveRemota ? plan.Local : plan.Remoto;

                        ladoMueve.Add(new OperacionSync { Tipo = TipoOperacion.Renumerar, Id = id, NuevoId = nuevo, Uuid = mueve.Uuid });
                        ladoMueve.Add(Op(TipoOperacion.Insertar, queda));
                        otroLado.Add(Op(TipoOperacion.Insertar, mueve.ConId(nuevo)));
                    }
                }
                else if (el is not null)
                {
                    // Solo aquí: si ya era común (≤ línea base), el otro la borró → se borra aquí; si no, es nueva → se envía
                    if (id <= lineaBase) plan.Local.Add(Op(TipoOperacion.Borrar, el, enviarDatos: false));
                    else plan.Remoto.Add(Op(TipoOperacion.Insertar, el));
                }
                else if (er is not null)
                {
                    // Solo allí: si ya era común, se borró aquí → se borra allí; si no, es nueva → se recibe
                    if (id <= lineaBase) plan.Remoto.Add(Op(TipoOperacion.Borrar, er, enviarDatos: false));
                    else plan.Local.Add(Op(TipoOperacion.Insertar, er));
                }
            }

            plan.SecuenciaFinal = siguiente - 1;
            plan.Local.Sort((a, b) => a.Tipo.CompareTo(b.Tipo));
            plan.Remoto.Sort((a, b) => a.Tipo.CompareTo(b.Tipo));
            return plan;
        }

        private static OperacionSync Op(TipoOperacion tipo, EntradaSync e, bool enviarDatos = true) => new()
        {
            Tipo = tipo,
            Id = e.Id,
            Uuid = e.Uuid,
            Entrada = enviarDatos ? e : null
        };

        public static DateTime Fecha(string iso) =>
            DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var f)
                ? f.ToUniversalTime()
                : DateTime.MinValue;
    }

    // ───────────────────────── Canal cifrado ─────────────────────────

    /// Mensajes con prefijo de longitud. Tras la autenticación, cada mensaje va cifrado con AES-GCM
    /// (una clave por sentido y un contador como nonce, así que un mensaje repetido o reordenado no se acepta).
    internal sealed class CanalSync : IDisposable
    {
        private const int MaxMensaje = 64 * 1024 * 1024;
        private const int TamTag = 16;

        private readonly Stream _flujo;
        private AesGcm? _envio, _recepcion;
        private ulong _contEnvio, _contRecepcion;

        public CanalSync(Stream flujo) => _flujo = flujo;

        public void ActivarCifrado(byte[] claveEnvio, byte[] claveRecepcion)
        {
            _envio = new AesGcm(claveEnvio, TamTag);
            _recepcion = new AesGcm(claveRecepcion, TamTag);
        }

        private static byte[] Nonce(ulong contador)
        {
            var n = new byte[12];
            BinaryPrimitives.WriteUInt64BigEndian(n.AsSpan(4), contador);
            return n;
        }

        public async Task EnviarAsync(MensajeSync mensaje, CancellationToken ct)
        {
            byte[] datos = JsonSerializer.SerializeToUtf8Bytes(mensaje, ContextoJsonSync.Default.MensajeSync);
            if (_envio is not null)
            {
                var cifrado = new byte[TamTag + datos.Length];
                _envio.Encrypt(Nonce(_contEnvio++), datos, cifrado.AsSpan(TamTag), cifrado.AsSpan(0, TamTag));
                datos = cifrado;
            }
            var longitud = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(longitud, datos.Length);
            await _flujo.WriteAsync(longitud, ct);
            await _flujo.WriteAsync(datos, ct);
            await _flujo.FlushAsync(ct);
        }

        public async Task<MensajeSync> RecibirAsync(CancellationToken ct)
        {
            var longitud = new byte[4];
            await _flujo.ReadExactlyAsync(longitud, ct);
            int n = BinaryPrimitives.ReadInt32BigEndian(longitud);
            if (n <= 0 || n > MaxMensaje) throw new InvalidDataException("Mensaje de tamaño no válido.");

            var datos = new byte[n];
            await _flujo.ReadExactlyAsync(datos, ct);
            if (_recepcion is not null)
            {
                if (n < TamTag) throw new InvalidDataException("Mensaje cifrado demasiado corto.");
                var plano = new byte[n - TamTag];
                _recepcion.Decrypt(Nonce(_contRecepcion++), datos.AsSpan(TamTag), datos.AsSpan(0, TamTag), plano);
                datos = plano;
            }
            return JsonSerializer.Deserialize(datos, ContextoJsonSync.Default.MensajeSync)
                   ?? throw new InvalidDataException("Mensaje vacío.");
        }

        public void Dispose()
        {
            _envio?.Dispose();
            _recepcion?.Dispose();
        }
    }

    // ───────────────────────── Motor ─────────────────────────

    public enum EstadoRemoto { Listo, NoConfiaEnNosotros, ClaveDistinta, EstructuraDistinta, SincronizacionDesactivada, Error }

    public sealed record DispositivoEncontrado(IPAddress Ip, string? Nombre, string? Dispositivo, EstadoRemoto Estado, string Mensaje);

    public sealed record ResultadoSesion(bool Ok, string Mensaje);

    /// Servidor (escucha en el puerto) y cliente (busca y sincroniza) entre dispositivos con la misma contraseña maestra.
    internal sealed class MotorSync : IDisposable
    {
        public const int PuertoPorDefecto = 53110;
        private const int VersionProtocolo = 1;
        private static readonly TimeSpan TiempoSesion = TimeSpan.FromSeconds(90);

        private readonly BaseDatos _bd;
        private readonly SemaphoreSlim _sesion = new(1, 1);
        private TcpListener? _escucha;
        private CancellationTokenSource? _cts;

        /// Decide si se habla con una IP (dispositivos de confianza por SSID / MAC / IP). La pone la app.
        public Func<IPAddress, bool> EsConfiable { get; set; } = _ => false;

        public event Action<string>? Registro;
        public event Action? DatosCambiados;

        public int? PuertoEscucha { get; private set; }

        public MotorSync(BaseDatos bd) => _bd = bd;

        private void Log(string texto) => Registro?.Invoke($"{DateTime.Now:HH:mm:ss}  {texto}");

        /// Impide sesiones mientras se cambia la estructura o la contraseña maestra.
        public async Task<IDisposable> BloquearAsync()
        {
            await _sesion.WaitAsync();
            return new Liberador(_sesion);
        }

        private sealed class Liberador(SemaphoreSlim s) : IDisposable
        {
            private int _hecho;
            public void Dispose() { if (Interlocked.Exchange(ref _hecho, 1) == 0) s.Release(); }
        }

        // ── Servidor ──

        public void Iniciar(int puerto)
        {
            if (PuertoEscucha == puerto) return;
            Detener();
            var escucha = new TcpListener(IPAddress.Any, puerto);
            escucha.Start();
            _escucha = escucha;
            _cts = new CancellationTokenSource();
            PuertoEscucha = puerto;
            Log($"Escuchando en el puerto {puerto}.");
            _ = AceptarAsync(escucha, _cts.Token);
        }

        public void Detener()
        {
            if (_escucha is null) return;
            _cts?.Cancel();
            _escucha.Stop();
            _escucha = null;
            PuertoEscucha = null;
            Log("Puerto cerrado.");
        }

        private async Task AceptarAsync(TcpListener escucha, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient cliente;
                try { cliente = await escucha.AcceptTcpClientAsync(ct); }
                catch (Exception) { return; }
                _ = AtenderAsync(cliente, ct);
            }
        }

        private static IPAddress Normalizar(IPAddress ip) => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;

        private async Task AtenderAsync(TcpClient cliente, CancellationToken ctGeneral)
        {
            using var _ = cliente;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctGeneral);
            cts.CancelAfter(TiempoSesion);
            var ct = cts.Token;
            var ip = Normalizar(((IPEndPoint)cliente.Client.RemoteEndPoint!).Address);

            using var canal = new CanalSync(cliente.GetStream());
            bool bloqueado = false;
            bool cambios = false;
            bool autenticado = false;
            try
            {
                var hola = await canal.RecibirAsync(ct);
                if (hola.Tipo != "hola" || hola.Version != VersionProtocolo || hola.Nonce is null || hola.Dispositivo is null)
                    return;

                string? rechazo =
                    !EsConfiable(ip) ? "NoConfiable" :
                    _bd.ClaveSync is null ? "Desactivada" : null;
                if (rechazo is not null)
                {
                    await canal.EnviarAsync(new MensajeSync { Tipo = "hola", Version = VersionProtocolo, Error = rechazo }, ct);
                    Log(rechazo == "NoConfiable"
                        ? $"Rechazada conexión de {ip}: no es un dispositivo de confianza."
                        : $"Rechazada conexión de {ip}: la sincronización no está activada.");
                    return;
                }

                using var bd = _bd.CrearConexionAdicional();
                byte[] clave = _bd.ClaveSync!;
                string huella = bd.HuellaEstructura();
                string nonceServidor = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

                var respuesta = new MensajeSync
                {
                    Tipo = "hola",
                    Version = VersionProtocolo,
                    Dispositivo = bd.DispositivoId,
                    Nombre = Environment.MachineName,
                    Nonce = nonceServidor,
                    Huella = huella,
                    Prueba = Prueba(clave, "S", hola.Nonce, nonceServidor, hola.Dispositivo, bd.DispositivoId, huella),
                    Error = hola.Huella != huella ? "EstructuraDistinta" : null
                };
                await canal.EnviarAsync(respuesta, ct);
                if (respuesta.Error is not null) return;

                var prueba = await canal.RecibirAsync(ct);
                string esperada = Prueba(clave, "C", hola.Nonce, nonceServidor, hola.Dispositivo, bd.DispositivoId, huella);
                if (prueba.Prueba is null || !IgualesSeguro(prueba.Prueba, esperada))
                {
                    Log($"Autenticación fallida desde {ip} (contraseña maestra distinta).");
                    return;
                }

                canal.ActivarCifrado(Clave(clave, hola.Nonce, nonceServidor, "s2c"), Clave(clave, hola.Nonce, nonceServidor, "c2s"));
                autenticado = true;
                await _sesion.WaitAsync(ct);
                bloqueado = true;
                bd.RecargarColumnas();

                string nombreRemoto = hola.Nombre ?? ip.ToString();
                while (true)
                {
                    var m = await canal.RecibirAsync(ct);
                    switch (m.Tipo)
                    {
                        case "estado":
                            await canal.EnviarAsync(new MensajeSync { Tipo = "estado", Estado = bd.Estado(hola.Dispositivo) }, ct);
                            break;
                        case "aplicar":
                            var res = bd.Aplicar(m.Operaciones ?? new(), new Ajustes(bd).OpcionesSync, m.SecuenciaFinal);
                            cambios |= res.Aplicadas > 0;
                            await canal.EnviarAsync(new MensajeSync { Tipo = "resultado", Resultado = res }, ct);
                            break;
                        case "fin":
                            bd.GuardarPar(hola.Dispositivo, nombreRemoto, m.LineaBase);
                            await canal.EnviarAsync(new MensajeSync { Tipo = "ok" }, ct);
                            Log($"Sincronizado con {nombreRemoto} ({ip}) a petición suya.");
                            return;
                        default:
                            return;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException
                                          or InvalidDataException or JsonException or CryptographicException)
            {
                // Antes de autenticarse es normal que se corte (una búsqueda solo saluda y se va)
                if (autenticado) Log($"Conexión con {ip} interrumpida.");
            }
            finally
            {
                if (bloqueado) _sesion.Release();
                if (cambios) DatosCambiados?.Invoke();
            }
        }

        // ── Cliente ──

        private sealed record Saludo(CanalSync Canal, TcpClient Cliente, MensajeSync Respuesta, string NonceCliente, string Huella);

        /// Conecta y saluda. Devuelve el saludo (o null) y el estado del otro lado.
        private async Task<(Saludo? saludo, EstadoRemoto estado)> SaludarAsync(
            BaseDatos bd, IPAddress ip, int puerto, TimeSpan tiempoConexion, CancellationToken ct)
        {
            var cliente = new TcpClient();
            try
            {
                using (var conexion = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    conexion.CancelAfter(tiempoConexion);
                    await cliente.ConnectAsync(ip, puerto, conexion.Token);
                }

                var canal = new CanalSync(cliente.GetStream());
                string nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                string huella = bd.HuellaEstructura();
                await canal.EnviarAsync(new MensajeSync
                {
                    Tipo = "hola",
                    Version = VersionProtocolo,
                    Dispositivo = bd.DispositivoId,
                    Nombre = Environment.MachineName,
                    Nonce = nonce,
                    Huella = huella
                }, ct);
                var resp = await canal.RecibirAsync(ct);

                EstadoRemoto estado = resp.Error switch
                {
                    "NoConfiable" => EstadoRemoto.NoConfiaEnNosotros,
                    "Desactivada" => EstadoRemoto.SincronizacionDesactivada,
                    "EstructuraDistinta" => EstadoRemoto.EstructuraDistinta,
                    null => EstadoRemoto.Listo,
                    _ => EstadoRemoto.Error
                };
                if (estado == EstadoRemoto.Listo)
                {
                    string esperada = Prueba(_bd.ClaveSync!, "S", nonce, resp.Nonce ?? "", bd.DispositivoId, resp.Dispositivo ?? "", huella);
                    if (resp.Prueba is null || !IgualesSeguro(resp.Prueba, esperada)) estado = EstadoRemoto.ClaveDistinta;
                }
                return (new Saludo(canal, cliente, resp, nonce, huella), estado);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException
                                          or InvalidDataException or JsonException)
            {
                cliente.Dispose();
                return (null, EstadoRemoto.Error);
            }
        }

        private static string TextoEstado(EstadoRemoto e) => e switch
        {
            EstadoRemoto.Listo => "Listo para sincronizar",
            EstadoRemoto.NoConfiaEnNosotros => "Sello, pero no confía en este equipo",
            EstadoRemoto.ClaveDistinta => "Sello con otra contraseña maestra",
            EstadoRemoto.EstructuraDistinta => "Sello con columnas distintas",
            EstadoRemoto.SincronizacionDesactivada => "Sello con la sincronización desactivada",
            _ => "No responde como Sello"
        };

        public async Task<ResultadoSesion> SincronizarAsync(IPAddress ip, int puerto, CancellationToken ct = default)
        {
            ip = Normalizar(ip);
            if (_bd.ClaveSync is null) return new(false, "La sincronización no está activada en este equipo.");
            if (!EsConfiable(ip)) return new(false, $"{ip} no es un dispositivo de confianza.");

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TiempoSesion);
            using var bd = _bd.CrearConexionAdicional();

            var (saludo, estado) = await SaludarAsync(bd, ip, puerto, TimeSpan.FromSeconds(3), cts.Token);
            if (saludo is null || estado != EstadoRemoto.Listo)
            {
                if (saludo is not null) { saludo.Canal.Dispose(); saludo.Cliente.Dispose(); }
                var m = $"No se pudo sincronizar con {ip} ({TextoEstado(estado)}).";
                Log(m);
                return new(false, m);
            }

            using var cliente = saludo.Cliente;
            using var canal = saludo.Canal;
            var resp = saludo.Respuesta;
            byte[] clave = _bd.ClaveSync!;
            string idRemoto = resp.Dispositivo!;
            string nombreRemoto = resp.Nombre ?? ip.ToString();
            bool bloqueado = false;
            try
            {
                await canal.EnviarAsync(new MensajeSync
                {
                    Tipo = "prueba",
                    Prueba = Prueba(clave, "C", saludo.NonceCliente, resp.Nonce!, bd.DispositivoId, idRemoto, saludo.Huella)
                }, cts.Token);
                canal.ActivarCifrado(Clave(clave, saludo.NonceCliente, resp.Nonce!, "c2s"), Clave(clave, saludo.NonceCliente, resp.Nonce!, "s2c"));

                await _sesion.WaitAsync(cts.Token);
                bloqueado = true;
                bd.RecargarColumnas();

                await canal.EnviarAsync(new MensajeSync { Tipo = "estado" }, cts.Token);
                var remoto = (await canal.RecibirAsync(cts.Token)).Estado ?? throw new InvalidDataException("Sin estado.");
                var local = bd.Estado(idRemoto);

                // Si un lado no guardó la última línea base, se usa la menor: más altas, ningún borrado de más
                var plan = PlanificadorSync.Planificar(local, remoto, Math.Min(local.LineaBase, remoto.LineaBase));

                await canal.EnviarAsync(new MensajeSync { Tipo = "aplicar", Operaciones = plan.Remoto, SecuenciaFinal = plan.SecuenciaFinal }, cts.Token);
                var resRemoto = (await canal.RecibirAsync(cts.Token)).Resultado ?? new ResultadoAplicar();
                var resLocal = bd.Aplicar(plan.Local, new Ajustes(bd).OpcionesSync, plan.SecuenciaFinal);

                // La línea base solo avanza si ambos lados aplicaron todo (si no, la próxima vez se reintenta)
                bool completo = resLocal.Rechazadas == 0 && resRemoto.Rechazadas == 0;
                long? lineaBase = completo ? plan.SecuenciaFinal : null;
                bd.GuardarPar(idRemoto, nombreRemoto, lineaBase);
                await canal.EnviarAsync(new MensajeSync { Tipo = "fin", LineaBase = lineaBase }, cts.Token);
                await canal.RecibirAsync(cts.Token);

                if (resLocal.Aplicadas > 0) DatosCambiados?.Invoke();

                var texto = $"Sincronizado con {nombreRemoto} ({ip}): {resLocal.Aplicadas} cambio(s) aquí, {resRemoto.Aplicadas} allí.";
                int rechazadas = resLocal.Rechazadas + resRemoto.Rechazadas;
                if (rechazadas > 0)
                    texto += $" {rechazadas} no aplicado(s): " + string.Join(" ", resLocal.Errores.Concat(resRemoto.Errores).Take(3));
                Log(texto);
                return new(rechazadas == 0, texto);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException
                                          or InvalidDataException or JsonException or CryptographicException)
            {
                var m = $"Sincronización con {nombreRemoto} interrumpida.";
                Log(m);
                return new(false, m);
            }
            finally
            {
                if (bloqueado) _sesion.Release();
            }
        }

        // ── Descubrimiento ──

        /// IPs de las redes locales (la /24 de cada interfaz IPv4 activa), sin las propias.
        public static List<IPAddress> CandidatosRedLocal()
        {
            var propias = new HashSet<IPAddress>();
            var candidatos = new HashSet<IPAddress>();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;
                foreach (var dir in nic.GetIPProperties().UnicastAddresses)
                {
                    if (dir.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var b = dir.Address.GetAddressBytes();
                    if (b[0] == 169 && b[1] == 254) continue; // sin DHCP
                    propias.Add(dir.Address);
                    for (int i = 1; i < 255; i++)
                        candidatos.Add(new IPAddress(new[] { b[0], b[1], b[2], (byte)i }));
                }
            }
            candidatos.ExceptWith(propias);
            return candidatos.ToList();
        }

        /// Busca equipos con el puerto abierto en la red local y les pregunta si son Sello.
        public async Task<List<DispositivoEncontrado>> DescubrirAsync(int puerto, IEnumerable<IPAddress>? candidatos = null,
                                                                      CancellationToken ct = default)
        {
            var encontrados = new List<DispositivoEncontrado>();
            if (_bd.ClaveSync is null)
            {
                Log("Activa la sincronización para buscar dispositivos.");
                return encontrados;
            }

            var lista = (candidatos ?? CandidatosRedLocal()).ToList();
            using var limite = new SemaphoreSlim(64);
            // SaludarAsync solo lee de bd la huella y el ID del dispositivo (en memoria), así que se puede compartir
            using var bd = _bd.CrearConexionAdicional();

            var tareas = lista.Select(async ip =>
            {
                await limite.WaitAsync(ct);
                try
                {
                    var (saludo, estado) = await SaludarAsync(bd, ip, puerto, TimeSpan.FromMilliseconds(400), ct);
                    if (saludo is null)
                        return; // puerto cerrado o no es Sello
                    using (saludo.Cliente)
                    using (saludo.Canal)
                    {
                        lock (encontrados)
                            encontrados.Add(new DispositivoEncontrado(ip, saludo.Respuesta.Nombre, saludo.Respuesta.Dispositivo,
                                                                      estado, TextoEstado(estado)));
                    }
                }
                finally { limite.Release(); }
            });
            await Task.WhenAll(tareas);
            return encontrados.OrderBy(e => e.Ip.GetAddressBytes()[3]).ToList();
        }

        // ── Criptografía del protocolo ──

        private static string Prueba(byte[] clave, string rol, string nonceC, string nonceS, string idC, string idS, string huella)
        {
            var datos = Encoding.UTF8.GetBytes($"Sello-prueba-v1|{rol}|{nonceC}|{nonceS}|{idC}|{idS}|{huella}");
            return Convert.ToBase64String(HMACSHA256.HashData(clave, datos));
        }

        private static byte[] Clave(byte[] clave, string nonceC, string nonceS, string sentido) =>
            HKDF.DeriveKey(HashAlgorithmName.SHA256, clave, 32,
                           Encoding.UTF8.GetBytes(nonceC + "|" + nonceS),
                           Encoding.UTF8.GetBytes("Sello-sesion-v1|" + sentido));

        private static bool IgualesSeguro(string a, string b) =>
            CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

        public void Dispose()
        {
            Detener();
            _cts?.Dispose();
        }
    }
}
