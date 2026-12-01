
using Microsoft.UI.Xaml;
using System.Text.Json;
using System;
using System.Net.Http;
using System.Reflection.Emit;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Microsoft.UI.Xaml.Controls;
using System.IO;

namespace Sello
{
    public sealed partial class Inicio : Window
    {
        // Versión instalada: la del manifiesto si la app está empaquetada (MSIX),
        // o la del ensamblado (<Version> en Sello.csproj) si es la versión portable.
        public static readonly string Version = LeerVersion();

        private static string LeerVersion()
        {
            try
            {
                var v = Package.Current.Id.Version;
                return $"{v.Major}.{v.Minor}.{v.Build}";
            }
            catch (InvalidOperationException)
            {
                // Sin identidad de paquete (portable): Package.Current no existe
                var v = typeof(Inicio).Assembly.GetName().Version ?? new System.Version(0, 0, 0);
                return $"{v.Major}.{v.Minor}.{v.Build}";
            }
        }

        // Cliente HTTP reutilizable
        private static readonly HttpClient client = new HttpClient();

        public Inicio()
        {
            InitializeComponent();
            Ventanas.Dimensionar(this, 385, 345, redimensionable: false);

            this.Title = $"Sello v{Version}";

            // Comprobar actualizaciones
            _ = ComprobarVersionAsync();
        }
        private async Task ComprobarVersionAsync()
        {
            try
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Sello-App");

                string url = "https://api.github.com/repos/Cicker21/Sello/releases/latest";

                HttpResponseMessage response = await client.GetAsync(url);
                response.EnsureSuccessStatusCode();

                string responseBody = await response.Content.ReadAsStringAsync();

                using JsonDocument json = JsonDocument.Parse(responseBody);

                string tagName = json.RootElement
                    .GetProperty("tag_name")
                    .GetString() ?? "";


                if (string.IsNullOrWhiteSpace(tagName))
                {
                    VersionT.Text = "No se pudo obtener la versión disponible.";
                    return;
                }

                // Eliminar la v inicial (v2.0.0 -> 2.0.0)
                string latestVersion = tagName.Trim().TrimStart('v', 'V').TrimStart('.');

                // Comparar versiones
                if (System.Version.TryParse(latestVersion, out System.Version? remote) &&
                    System.Version.TryParse(Version, out System.Version? local))
                {
                    if (remote > local)
                    {
                        VersionT.Text = $"Hay una nueva versión: v{latestVersion}";
                    }
                    else
                    {
                        VersionT.Text = $"Sello: v{Version}";
                    }
                }
                else
                {
                    VersionT.Text = "No se pudo interpretar la versión.";
                }
            }
            catch (Exception)
            {
                VersionT.Text = "No se pudo comprobar si hay actualizaciones.";
            }
        }

        private void ContraCB_Check(object sender, RoutedEventArgs e)
        {
            if (ContraCB.IsChecked == true)
            {
                ContraTF.PasswordRevealMode = PasswordRevealMode.Visible;
            }
            else
            {
                ContraTF.PasswordRevealMode = PasswordRevealMode.Peek;
            }
        }

        private void ContraTF_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;

                if (string.IsNullOrWhiteSpace(ContraTF.Password))
                {
                    return;
                }
                else
                {
                    avanzar_Form(ContraTF.Password);
                }
            }
        }

        private void Button_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(ContraTF.Password))
            {
                return;
            }
            else
            {
                avanzar_Form(ContraTF.Password);
            }
        }

        private async void avanzar_Form(string contra)
        {
            string ruta = BaseDatos.RutaPorDefecto;

            // No hay base de datos: se crea desde Generator
            if (!BaseDatos.Existe(ruta))
            {
                new Generator(contra).Activate();
                Close();
                return;
            }

            // Hay base de datos: se intenta abrir con la contraseña dada
            MostrarError(null);
            Ocupado(true);
            ResultadoApertura resultado;
            try
            {
                // PBKDF2 (600.000 iteraciones) tarda: fuera del hilo de UI
                resultado = await Task.Run(() => BaseDatos.Abrir(ruta, contra));
            }
            catch (Exception)
            {
                // Solo fallos imprevistos (archivo bloqueado, disco…). Sin detalles técnicos en pantalla.
                Ocupado(false);
                MostrarError("No se pudo abrir la base de datos. Inténtalo de nuevo.");
                return;
            }

            if (resultado.Bd is BaseDatos bd)
            {
                new Main(bd).Activate();
                Close();
                return;
            }

            Ocupado(false);
            MostrarError(resultado.Mensaje);
            if (resultado.Error == ErrorApertura.ContraseñaIncorrecta)
            {
                ContraTF.Password = "";
                ContraTF.Focus(FocusState.Programmatic);
            }
        }

        private void Ocupado(bool ocupado)
        {
            CargandoPR.IsActive = ocupado;
            ContraTF.IsEnabled = !ocupado;
            ValidarBtn.IsEnabled = !ocupado;
        }

        private void MostrarError(string? mensaje)
        {
            ErrorT.Text = mensaje ?? "";
            ErrorT.Visibility = mensaje is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
