using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace Sello
{
    public sealed class OpcionesGenerador
    {
        public int Longitud { get; set; } = 20;
        public bool Mayusculas { get; set; } = true;
        public bool Minusculas { get; set; } = true;
        public bool Numeros { get; set; } = true;
        public bool Simbolos { get; set; } = true;
        /// Añade Ñ/ñ y Ç/ç a las letras.
        public bool EnyeCedilla { get; set; } = true;
    }

    /// Contraseñas aleatorias con RandomNumberGenerator (criptográfico, sin sesgo).
    public static class GeneradorContraseñas
    {
        public const int LongitudMinima = 4;
        public const int LongitudMaxima = 128;

        public const string Mayusculas = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        public const string Minusculas = "abcdefghijklmnopqrstuvwxyz";
        public const string Numeros = "0123456789";
        public const string Simbolos = "!@#$€%&*()-_=+[]{};:,.<>/\\?¿~^ºª\"'`´¨|";

        public static List<string> Conjuntos(OpcionesGenerador o)
        {
            var conjuntos = new List<string>();
            if (o.Mayusculas) conjuntos.Add(Mayusculas + (o.EnyeCedilla ? "ÑÇ" : ""));
            if (o.Minusculas) conjuntos.Add(Minusculas + (o.EnyeCedilla ? "ñç" : ""));
            if (o.Numeros) conjuntos.Add(Numeros);
            if (o.Simbolos) conjuntos.Add(Simbolos);
            return conjuntos;
        }

        /// Genera una contraseña con al menos un carácter de cada conjunto elegido.
        public static string Generar(OpcionesGenerador o)
        {
            var conjuntos = Conjuntos(o);
            if (conjuntos.Count == 0) throw new ArgumentException("Elige al menos un tipo de carácter.");

            int longitud = Math.Clamp(o.Longitud, Math.Max(LongitudMinima, conjuntos.Count), LongitudMaxima);
            string todos = string.Concat(conjuntos);

            var caracteres = new char[longitud];
            for (int i = 0; i < conjuntos.Count; i++)
                caracteres[i] = Elegir(conjuntos[i]);
            for (int i = conjuntos.Count; i < longitud; i++)
                caracteres[i] = Elegir(todos);

            // Barajar (Fisher-Yates) para que los obligatorios no queden siempre al principio
            for (int i = longitud - 1; i > 0; i--)
            {
                int j = RandomNumberGenerator.GetInt32(i + 1);
                (caracteres[i], caracteres[j]) = (caracteres[j], caracteres[i]);
            }

            string resultado = new(caracteres);
            Array.Clear(caracteres);
            return resultado;
        }

        private static char Elegir(string conjunto) => conjunto[RandomNumberGenerator.GetInt32(conjunto.Length)];

        /// Bits de entropía aproximados (longitud × log2 del alfabeto).
        public static double Entropia(OpcionesGenerador o)
        {
            int alfabeto = Conjuntos(o).Sum(c => c.Length);
            return alfabeto == 0 ? 0 : o.Longitud * Math.Log2(alfabeto);
        }

        public static string Fortaleza(double bits) => bits switch
        {
            < 40 => "Muy débil",
            < 60 => "Débil",
            < 80 => "Aceptable",
            < 110 => "Fuerte",
            _ => "Muy fuerte"
        };
    }

    /// Recuerda en memoria la última contraseña generada durante un tiempo, para proponerla al añadir.
    public static class MemoriaContraseña
    {
        private static string? _valor;
        private static DateTime _hasta;

        public static void Guardar(string contraseña, TimeSpan duracion)
        {
            _valor = contraseña;
            _hasta = DateTime.UtcNow + duracion;
        }

        public static string? Obtener() => _valor is not null && DateTime.UtcNow <= _hasta ? _valor : null;

        public static void Olvidar() => _valor = null;
    }
}
