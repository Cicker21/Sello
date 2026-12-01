using System;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;

namespace Sello
{
    internal static class Portapapeles
    {
        /// Copia texto. Si es sensible: fuera del historial del portapapeles, sin sincronizar entre dispositivos
        /// y se borra pasados <paramref name="segundosBorrado"/> (0 = no se borra) si sigue siendo lo copiado.
        public static bool Copiar(string texto, bool sensible, int segundosBorrado)
        {
            var paquete = new DataPackage();
            paquete.SetText(texto);
            try
            {
                if (sensible)
                {
                    Clipboard.SetContentWithOptions(paquete,
                        new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
                    if (segundosBorrado > 0) _ = BorrarDespuesAsync(texto, TimeSpan.FromSeconds(segundosBorrado));
                }
                else
                {
                    Clipboard.SetContent(paquete);
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static async Task BorrarDespuesAsync(string texto, TimeSpan espera)
        {
            await Task.Delay(espera);
            try
            {
                if (await LeerTextoAsync() == texto) Clipboard.Clear();
            }
            catch (Exception) { /* portapapeles ocupado por otra app: se deja */ }
        }

        public static async Task<string?> LeerTextoAsync()
        {
            try
            {
                var contenido = Clipboard.GetContent();
                return contenido.Contains(StandardDataFormats.Text) ? await contenido.GetTextAsync() : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// ¿Parece una contraseña? (una sola palabra sin espacios, longitud razonable, ni URL ni email)
        public static bool PareceContraseña(string? texto) =>
            texto is { Length: >= 4 and <= 128 }
            && !texto.Any(char.IsWhiteSpace)
            && !texto.Contains('@')
            && !ImportadorCsv.EsDireccionWeb(texto);
    }
}
