#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;

namespace Nullscent.Core.Settings
{
    /// <summary>
    /// Suite determinista de calidad de búsqueda por intención (Top-1, Top-3, MRR, falsos positivos,
    /// desambiguación, tolerancia ortográfica) + benchmarks dedicados (--settings-bench) para Fase 9L.
    /// </summary>
    internal static class Phase9LSettingsDiscoveryTests
    {
        private static SettingsRegistry BuildRealLikeRegistry(out List<int> headers)
        {
            var reg = new SettingsRegistry();
            var hdrs = new List<int>();
            int idx = 0;

            void AddCat(SettingCategoryId cat, params string[] names)
            {
                int hIdx = idx++;
                hdrs.Add(hIdx);
                string title = SettingsRegistry.GetCategoryTitle(cat);
                reg.Register(new SettingDescriptor($"{cat}.header", title, cat, "", SettingControlKind.Header, SettingApplyBehavior.Immediate, hIdx, CanFavorite: false));
                foreach (string name in names)
                {
                    int i = idx++;
                    var sem = SettingsIntentEngine.BuildSemanticProfile(name, cat);
                    string id = $"{cat.ToString().ToLowerInvariant()}.{SettingsRegistry.Normalize(name).Replace(' ', '_')}";
                    string kw = SettingsRegistry.InferDefaultKeywords(name, cat, "");
                    reg.Register(new SettingDescriptor(id, name, cat, "", SettingControlKind.Selector,
                        name.Contains("Backend", StringComparison.OrdinalIgnoreCase) ? SettingApplyBehavior.RestartRequired : SettingApplyBehavior.Immediate,
                        i, sem.SimpleDescription, kw, true, null, sem));
                }
            }

            AddCat(SettingCategoryId.Library, "Ruta de osu!stable", "Canal de actualizaciones", "Actualizaciones", "Carpeta de logs");
            AddCat(SettingCategoryId.Display, "Modo de pantalla", "Resolución", "Mostrar FPS", "Límite de FPS", "Backend de presentación", "Escala de interfaz");
            AddCat(SettingCategoryId.Appearance, "Tema activo", "Movimiento reducido");
            AddCat(SettingCategoryId.Skin, "Skin activa", "Alta resolución", "Tamaño del cursor", "Iluminación de golpes", "Modo bajo rendimiento");
            AddCat(SettingCategoryId.Controls, "Asignar teclas (Keybinds)", "Entrada directa (Raw Input)", "Bloquear tecla Windows en partida");
            AddCat(SettingCategoryId.Gameplay, "Velocidad de desplazamiento", "Desplazamiento hacia abajo", "Posición de los receptores", "Reglas de juego", "Pérdida de vida");
            AddCat(SettingCategoryId.Practice, "Metrónomo (Shift+M)", "Cuenta regresiva", "Auto Retry (Alt+R)", "Velocidad progresiva", "Columnas activas", "Excluir columnas", "Perfil de práctica activo");
            AddCat(SettingCategoryId.Hud, "Barra de precisión", "Overlay de teclas", "Estadísticas en vivo en HUD", "Editor visual de HUD");
            AddCat(SettingCategoryId.Audio, "Volumen general", "Volumen de música", "Volumen de hitsounds", "Offset global de audio");
            AddCat(SettingCategoryId.Integrations, "Discord Rich Presence", "Estado de Discord");
            headers = hdrs;
            return reg;
        }

        public static void RunAll()
        {
            var reg = BuildRealLikeRegistry(out var headers);

            // Conjunto de evaluación completo: 30+ consultas obligatorias + 18 informales/con typos
            var evalCases = new (string Query, string[] ExpectedNameSubstrings, string Category)[]
            {
                // Obligatorias de intención
                ("El juego va lento", new[] { "Límite de FPS", "Modo bajo rendimiento", "Iluminación" }, "intent"),
                ("El juego se traba", new[] { "Límite de FPS", "Modo bajo rendimiento", "Backend" }, "intent"),
                ("Tengo pocos FPS", new[] { "Límite de FPS", "Mostrar FPS", "Modo bajo rendimiento" }, "intent"),
                ("Tengo un PC malo", new[] { "Modo bajo rendimiento", "Movimiento reducido", "Iluminación" }, "intent"),
                ("Las notas bajan muy rápido", new[] { "Velocidad de desplazamiento" }, "disambig"),
                ("Las notas bajan muy lento", new[] { "Velocidad de desplazamiento" }, "disambig"),
                ("La canción va muy rápido", new[] { "Velocidad progresiva" }, "disambig"),
                ("Quiero jugar más lento", new[] { "Velocidad progresiva" }, "intent"),
                ("No escucho las notas", new[] { "Volumen de hitsounds" }, "intent"),
                ("La música está muy fuerte", new[] { "Volumen de música", "Volumen general" }, "intent"),
                ("El sonido va atrasado", new[] { "Offset global" }, "intent"),
                ("Quiero practicar una parte", new[] { "Velocidad progresiva", "Perfil de práctica" }, "intent"),
                ("Quiero repetir una parte", new[] { "Velocidad progresiva", "Perfil de práctica" }, "intent"),
                ("Quiero practicar una mano", new[] { "Columnas activas", "Excluir columnas" }, "intent"),
                ("Quiero practicar la mano izquierda", new[] { "Columnas activas", "Excluir columnas" }, "intent"),
                ("Quiero mejorar poco a poco", new[] { "Velocidad progresiva" }, "intent"),
                ("Quiero reiniciar cuando fallo", new[] { "Auto Retry" }, "intent"),
                ("Quiero tiempo para prepararme", new[] { "Cuenta regresiva" }, "intent"),
                ("Quiero escuchar el ritmo", new[] { "Metrónomo" }, "intent"),
                ("Quiero saber si presiono muy temprano", new[] { "Barra de precisión" }, "intent"),
                ("Quiero ver mi precisión", new[] { "Estadísticas en vivo", "Barra de precisión" }, "intent"),
                ("Quiero ver las teclas que presiono", new[] { "Overlay de teclas" }, "intent"),
                ("Las letras son muy pequeñas", new[] { "Escala de interfaz" }, "intent"),
                ("No entiendo los textos", new[] { "Escala de interfaz" }, "intent"),
                ("El juego se ve borroso", new[] { "Resolución" }, "intent"),
                ("Quiero jugar en toda la pantalla", new[] { "Modo de pantalla" }, "intent"),
                ("Quiero cambiar las teclas", new[] { "Asignar teclas" }, "intent"),
                ("Quiero cambiar cómo se ven las notas", new[] { "Skin activa" }, "intent"),
                ("No encuentro mis canciones", new[] { "Ruta de osu!stable" }, "intent"),
                ("Quiero importar canciones de osu", new[] { "Ruta de osu!stable" }, "intent"),
                ("No quiero que Discord muestre lo que juego", new[] { "Discord Rich Presence" }, "negation"),
                ("Quiero ver cómo jugué antes", new[] { "Estadísticas en vivo" }, "intent"),
                ("Quiero competir contra mi partida anterior", new[] { "Estadísticas en vivo" }, "intent"),

                // Expresiones informales y errores ortográficos
                ("el juego anda lento", new[] { "Límite de FPS", "Modo bajo rendimiento" }, "informal"),
                ("me da lag", new[] { "Límite de FPS", "Modo bajo rendimiento" }, "informal"),
                ("se pega", new[] { "Límite de FPS", "Modo bajo rendimiento" }, "informal"),
                ("tengo tirones", new[] { "Límite de FPS", "Modo bajo rendimiento" }, "informal"),
                ("pc lento", new[] { "Modo bajo rendimiento", "Límite de FPS" }, "informal"),
                ("no escucho na", new[] { "Volumen de hitsounds", "Volumen de música", "Volumen general" }, "informal"),
                ("mucho ruido", new[] { "Volumen de música", "Volumen general" }, "informal"),
                ("notas muy rapidas", new[] { "Velocidad de desplazamiento" }, "informal"),
                ("quiero bajar velocidad", new[] { "Velocidad progresiva", "Velocidad de desplazamiento" }, "informal"),
                ("como cambio las teclas", new[] { "Asignar teclas" }, "informal"),
                ("como saco discord", new[] { "Discord Rich Presence" }, "informal"),
                ("metronmo", new[] { "Metrónomo" }, "typo"),
                ("cuenta regresiba", new[] { "Cuenta regresiva" }, "typo"),
                ("pantaya completa", new[] { "Modo de pantalla" }, "typo"),
                ("quiero practicar lns", new[] { "Reglas de juego" }, "informal"),
                ("como repito una parte", new[] { "Velocidad progresiva", "Perfil de práctica" }, "informal"),
                ("letras chicas", new[] { "Escala de interfaz" }, "informal"),
                ("no veo bien", new[] { "Escala de interfaz", "Resolución" }, "informal")
            };

            int top1 = 0, top3 = 0, total = evalCases.Length;
            double mrrSum = 0.0;
            var missed = new List<string>();

            foreach (var (query, expected, _) in evalCases)
            {
                var resp = reg.Search(query, headers, null, null, null);
                var nonHeaderNames = new List<string>();
                foreach (int i in resp.VisibleIndices)
                {
                    if (reg.TryGetByItemIndex(i, out var d) && d != null && d.ControlKind != SettingControlKind.Header)
                        nonHeaderNames.Add(d.DisplayName);
                }

                int firstRank = -1;
                for (int r = 0; r < nonHeaderNames.Count; r++)
                {
                    foreach (string exp in expected)
                    {
                        if (nonHeaderNames[r].Contains(exp, StringComparison.OrdinalIgnoreCase))
                        {
                            firstRank = r + 1;
                            break;
                        }
                    }
                    if (firstRank > 0) break;
                }

                if (firstRank == 1) top1++;
                if (firstRank is >= 1 and <= 3) top3++;
                if (firstRank > 0) mrrSum += 1.0 / firstRank;
                else missed.Add(query);
            }

            double top1Pct = 100.0 * top1 / total;
            double top3Pct = 100.0 * top3 / total;
            double mrr = mrrSum / total;
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "[Phase9LQuality] Queries={0} | Top-1={1:F1}% ({2}/{0}) | Top-3={3:F1}% ({4}/{0}) | MRR={5:F3}",
                total, top1Pct, top1, top3Pct, top3, mrr));

            if (missed.Count > 0)
                Console.WriteLine("[Phase9LQuality] Missed: " + string.Join(" | ", missed));

            Check(top3Pct >= 95.0, $"Top-3 Accuracy must be >= 95% (got {top3Pct:F1}%)");

            // Consulta sin resultados válidos -> 0 falsos positivos + no lanza excepciones
            var nonsense = reg.Search("zxqwvbnm plokijuh", headers, null, null, null);
            Check(nonsense.VisibleIndices.Count == 0, "nonsense query returns 0 false positives");

            // Desambiguación estricta: "notas muy rapidas" != "la cancion va muy rapido"
            var notesFast = reg.Search("las notas bajan muy rapido", headers, null, null, null);
            var songFast = reg.Search("la cancion va muy rapido", headers, null, null, null);
            Check(FirstResultName(reg, notesFast).Contains("desplazamiento", StringComparison.OrdinalIgnoreCase),
                "notes speed disambiguates to scroll speed first");
            Check(FirstResultName(reg, songFast).Contains("progresiva", StringComparison.OrdinalIgnoreCase),
                "song speed disambiguates to playback/progressive rate first");

            // Todos los objetivos guiados devuelven resultados válidos usando el mismo motor
            foreach (var g in SettingsIntentEngine.GuidedGoals)
            {
                var r = reg.Search(g.Query, headers, null, null, null);
                Check(r.VisibleIndices.Count > 0, $"guided goal '{g.Label}' returns results");
            }

            RunOffsetCalibrationEngineChecks();

            Console.WriteLine("[Phase9LSettingsDiscoveryTests] All semantic, typo, disambiguation, guided & offset calibration assertions passed.");
        }

        private static void RunOffsetCalibrationEngineChecks()
        {
            var cal = new Nullscent.Audio.OffsetCalibrationEngine { Bpm = 120.0, CurrentOffsetMs = 0 };
            // 1) Simular auriculares con +40 ms de retraso (jugador golpea a 500*k + 40ms)
            for (int i = 1; i <= 4; i++)
            {
                var w = cal.RecordTap(i * 500.0 + 40.0);
                Check(w.IsWarmup && !w.Accepted, "first 4 taps are warmup");
            }
            // Outlier extremo (+240ms) debe ser descartado
            var outlier = cal.RecordTap(5 * 500.0 + 240.0);
            Check(outlier.IsOutlier && !outlier.Accepted, "extreme outlier rejected");

            // 12 golpes válidos con +40 ms (y uno aislado con +95 ms para probar robustez de mediana)
            for (int i = 6; i <= 16; i++)
                Check(cal.RecordTap(i * 500.0 + 40.0).Accepted, "valid late tap accepted");
            Check(cal.RecordTap(17 * 500.0 + 95.0).Accepted, "single jitter tap accepted");

            var snapLate = cal.GetSnapshot();
            Check(snapLate.HasReliableSuggestion, "12 samples are reliable");
            Check(Math.Abs(snapLate.MedianErrorMs - 40.0) < 0.01, $"median ignores single outlier (got {snapLate.MedianErrorMs})");
            Check(snapLate.SuggestedOffsetMs == -40, $"late +40ms must suggest GlobalOffsetMs=-40 (got {snapLate.SuggestedOffsetMs})");

            // 2) Aplicar -40 ms y volver a golpear con la misma latencia física (+40 ms) -> error debe quedar en 0 ms
            cal.CurrentOffsetMs = snapLate.SuggestedOffsetMs;
            cal.ResetSamples();
            for (int i = 1; i <= 14; i++)
                cal.RecordTap(i * 500.0 + 40.0);
            var snapVerified = cal.GetSnapshot();
            Check(Math.Abs(snapVerified.MedianErrorMs) < 0.01 && snapVerified.SuggestedOffsetMs == -40,
                $"applying suggested offset converges error to 0ms (got median={snapVerified.MedianErrorMs}, suggested={snapVerified.SuggestedOffsetMs})");

            // 3) Caso contrario: jugador golpea temprano (-25 ms) con offset 0 -> debe sugerir +25 ms
            cal.CurrentOffsetMs = 0;
            cal.ResetSamples();
            for (int i = 1; i <= 14; i++)
                cal.RecordTap(i * 500.0 - 25.0);
            var snapEarly = cal.GetSnapshot();
            Check(snapEarly.SuggestedOffsetMs == 25, $"early -25ms must suggest GlobalOffsetMs=+25 (got {snapEarly.SuggestedOffsetMs})");
        }

        public static void RunSettingsBenchmark()
        {
            Console.WriteLine("[Phase9LBench] Settings Discovery Benchmark (real registry + synthetic 100 / 500 / 1000 / 5000):");
            var swBuild = Stopwatch.StartNew();
            var realReg = BuildRealLikeRegistry(out var realHeaders);
            swBuild.Stop();
            MeasureRegistry("Real (~52 entries)", realReg, realHeaders, swBuild.Elapsed.TotalMilliseconds);

            foreach (int n in new[] { 100, 500, 1000, 5000 })
            {
                var sw = Stopwatch.StartNew();
                var synReg = BuildSyntheticRegistry(n, out var synHeaders);
                sw.Stop();
                MeasureRegistry($"Synthetic ({n})", synReg, synHeaders, sw.Elapsed.TotalMilliseconds);
            }
        }

        private static SettingsRegistry BuildSyntheticRegistry(int count, out List<int> headers)
        {
            var reg = BuildRealLikeRegistry(out headers);
            int idx = reg.Count;
            for (int i = idx; i < count; i++)
            {
                var cat = (SettingCategoryId)(i % 10);
                string name = $"Opción sintética {i}";
                reg.Register(new SettingDescriptor($"syn.{i}", name, cat, "Syn", SettingControlKind.Toggle,
                    SettingApplyBehavior.Immediate, i, $"Descripción sintética número {i}", $"synthetic option {i}"));
            }
            return reg;
        }

        private static void MeasureRegistry(string label, SettingsRegistry reg, List<int> headers, double buildMs)
        {
            var text = MeasureQueryStats(reg, headers, "discord", "audio");
            var intent = MeasureQueryStats(reg, headers, "el juego se traba", "las notas bajan muy rapido");
            var typo = MeasureQueryStats(reg, headers, "cuenta regresiba", "volumn de musika");
            int handles = Process.GetCurrentProcess().HandleCount;
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "[Phase9LBench] {0,-18} | Build={1,5:F2}ms | Text P50/P95={2,5:F3}/{3,5:F3}ms | Intent P50/P95={4,5:F3}/{5,5:F3}ms | Typo P50/P95={6,5:F3}/{7,5:F3}ms | IntentAlloc={8,6}B | Handles={9}",
                label, buildMs, text.P50Ms, text.P95Ms, intent.P50Ms, intent.P95Ms, typo.P50Ms, typo.P95Ms, intent.AllocBytes, handles));
        }

        private static (double P50Ms, double P95Ms, long AllocBytes) MeasureQueryStats(
            SettingsRegistry reg, List<int> headers, string queryA, string queryB)
        {
            // Warmup JIT
            _ = reg.Search(queryA, headers, null, null, null);
            _ = reg.Search(queryB, headers, null, null, null);

            const int reps = 60;
            var times = new double[reps];
            long allocStart = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < reps; i++)
            {
                // Alternar dos consultas distintas para garantizar medición uncached real
                string q = (i & 1) == 0 ? queryA : queryB;
                var sw = Stopwatch.StartNew();
                _ = reg.Search(q, headers, null, null, null);
                sw.Stop();
                times[i] = sw.Elapsed.TotalMilliseconds;
            }
            long allocPerQuery = (GC.GetAllocatedBytesForCurrentThread() - allocStart) / reps;
            Array.Sort(times);
            return (times[reps / 2], times[(int)(reps * 0.95)], allocPerQuery);
        }

        private static string FirstResultName(SettingsRegistry reg, SettingsSearchResponse resp)
        {
            foreach (int i in resp.VisibleIndices)
                if (reg.TryGetByItemIndex(i, out var d) && d != null && d.ControlKind != SettingControlKind.Header)
                    return d.DisplayName;
            return string.Empty;
        }

        private static void Check(bool cond, string msg)
        {
            if (!cond) throw new InvalidOperationException($"Phase9LSettingsDiscoveryTests failed: {msg}");
        }
    }
}
