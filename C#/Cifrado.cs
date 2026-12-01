using System;
using System.Security.Cryptography;
using System.Text;

namespace Sello
{
    
    /// Sesión de cifrado: se crea al desbloquear la bóveda y se libera al bloquearla.
    /// La clave se deriva una sola vez y se borra de memoria en Dispose().
    
    internal sealed class SesionCifrado : IDisposable
    {
        public const int Iteraciones = 600_000;
        public const int TamSal = 16;
        private const int TamClave = 32;   // AES-256
        private const int TamNonce = 12;   // tamaño estándar para GCM
        private const int TamTag = 16;     // tag completo, sin truncar

        private readonly byte[] _clave;
        private bool _liberada;

        /// Sal de la bóveda: aleatoria, creada una vez con NuevaSal()
        /// y guardada en claro junto al archivo
        
        public SesionCifrado(string contraseñaMaestra, byte[] sal)
        {
            _clave = Rfc2898DeriveBytes.Pbkdf2(
                contraseñaMaestra, sal, Iteraciones, HashAlgorithmName.SHA256, TamClave);
        }

        public static byte[] NuevaSal() => RandomNumberGenerator.GetBytes(TamSal);

        /// Opcional: identifica a qué entrada/campo pertenece el dato
        /// (p. ej. "entrada:42:password"). Se autentica pero no se cifra.
        
        public string Cifrar(string texto, string contexto = "")
        {
            ObjectDisposedException.ThrowIf(_liberada, this);

            byte[] plano = Encoding.UTF8.GetBytes(texto);
            byte[] ad = Encoding.UTF8.GetBytes(contexto);

            // Formato: [nonce 12][tag 16][texto cifrado]
            byte[] salida = new byte[TamNonce + TamTag + plano.Length];
            Span<byte> nonce = salida.AsSpan(0, TamNonce);
            Span<byte> tag = salida.AsSpan(TamNonce, TamTag);
            Span<byte> cifrado = salida.AsSpan(TamNonce + TamTag);

            RandomNumberGenerator.Fill(nonce); // nonce nuevo en CADA cifrado

            try
            {
                using var aes = new AesGcm(_clave, TamTag);
                aes.Encrypt(nonce, plano, cifrado, tag, ad);
                return Convert.ToBase64String(salida);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plano);
            }
        }

        public string Descifrar(string textoCifrado, string contexto = "")
        {
            ObjectDisposedException.ThrowIf(_liberada, this);

            byte[] datos = Convert.FromBase64String(textoCifrado);
            if (datos.Length < TamNonce + TamTag)
                throw new CryptographicException("Datos cifrados demasiado cortos.");

            ReadOnlySpan<byte> nonce = datos.AsSpan(0, TamNonce);
            ReadOnlySpan<byte> tag = datos.AsSpan(TamNonce, TamTag);
            ReadOnlySpan<byte> cifrado = datos.AsSpan(TamNonce + TamTag);
            byte[] plano = new byte[cifrado.Length];

            try
            {
                using var aes = new AesGcm(_clave, TamTag);
                // Si la clave es incorrecta o los datos se han alterado, lanza excepción.
                aes.Decrypt(nonce, cifrado, tag, plano, Encoding.UTF8.GetBytes(contexto));
                return Encoding.UTF8.GetString(plano);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plano);
            }
        }

        public void Dispose()
        {
            if (_liberada) return;
            CryptographicOperations.ZeroMemory(_clave);
            _liberada = true;
        }
    }
}