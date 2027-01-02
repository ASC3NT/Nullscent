#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using ManagedBass;
using Nullscent.Rulesets.Mania.Objects;

namespace Nullscent.Audio
{
    internal enum SampleOrigin
    {
        None,
        Beatmap,
        Skin,
        DefaultBank
    }

    internal readonly struct PreparedSampleEntry
    {
        public int Handle { get; }
        public SampleLoadStatus Status { get; }
        public int ByteSize { get; }
        public SampleOrigin Origin { get; }

        public PreparedSampleEntry(int handle, SampleLoadStatus status, int byteSize = 0, SampleOrigin origin = SampleOrigin.None)
        {
            Handle = handle;
            Status = status;
            ByteSize = byteSize;
            Origin = origin;
        }
    }

    internal readonly struct PreparedNoteAudio
    {
        public int[] Handles { get; }
        public float VolumeMultiplier { get; }

        public PreparedNoteAudio(int[] handles, float volumeMultiplier)
        {
            Handles = handles;
            VolumeMultiplier = volumeMultiplier;
        }
    }

    /// <summary>
    /// Reproduce hitsounds y SFX de gameplay/interfaz con latencia mínima usando BASS samples.
    /// - Resolución fiel a osu!: .wav -> .mp3 -> .ogg, bancos normal/soft/drum, customIndex en mapa,
    ///   silencio intencional (0 B o WAV RIFF sin frames) y fallback limpio a DefaultSoundBank en RAM.
    /// - Control anti-alzas: PlaybackConcurrency=6, coalescencia simultánea de acordes (<= 6 ms por handle),
    ///   escalado suave de capas simultáneas y debounce de UI (20 ms).
    /// - Presupuesto de memoria (32 MiB) y cero I/O en disco durante gameplay.
    /// </summary>
    public class HitSoundPlayer : IDisposable
    {
        public const int SampleConcurrency = 6;
        public const double ChordCoalesceWindowMs = 6.0;
        public const double UiDebounceWindowMs = 20.0;
        public const long MaxSampleCacheBytes = 32L * 1024 * 1024; // 32 MiB
        public const float ApplauseRelativeGain = 0.80f;
        public const float InterfaceSfxRelativeGain = 0.65f;
        public const float GameplaySfxRelativeGain = 0.90f;

        private readonly Dictionary<string, PreparedSampleEntry> _sampleCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, PreparedSampleEntry> _defaultCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, long> _lastPlayTicksByHandle = new();
        private readonly HashSet<string> _loggedWarnings = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _sync = new();

        private int _activeApplauseChannel;
        private int _activeGameplaySfxChannel;
        private bool _isInitialized;
        private float _hitsoundVolume = 1.0f;
        private string _baseDirectory = string.Empty;
        private string _skinDirectory = string.Empty;
        private long _cacheMemoryBytes;

        internal int SampleLookups { get; private set; }
        internal int PlayedCount { get; private set; }
        internal int CoalescedCount { get; private set; }
        internal int SilentSuppressedCount { get; private set; }
        internal int DroppedCount { get; private set; }
        internal long CacheMemoryBytes => _cacheMemoryBytes;
        internal int LoadedSampleCount => _sampleCache.Count;

        internal event Action? CacheCleared;

        public float HitsoundVolume
        {
            get => _hitsoundVolume;
            set => _hitsoundVolume = Math.Clamp(value, 0f, 1f);
        }

        public string BaseDirectory
        {
            get => _baseDirectory;
            set
            {
                value ??= string.Empty;
                if (string.Equals(_baseDirectory, value, StringComparison.OrdinalIgnoreCase)) return;
                _baseDirectory = value;
                ClearCache(notifyListeners: false);
            }
        }

        public string SkinDirectory
        {
            get => _skinDirectory;
            set
            {
                value ??= string.Empty;
                if (string.Equals(_skinDirectory, value, StringComparison.OrdinalIgnoreCase)) return;
                _skinDirectory = value;
                ClearCache(notifyListeners: false);
            }
        }

        public bool UseSkinHitsounds { get; set; } = true;
        public bool OverrideMapHitsounds { get; set; } = false;
        public bool UseDefaultFallback { get; set; } = true;

        public void Initialize()
        {
            if (_isInitialized)
                return;

            _isInitialized = true;
            Console.WriteLine("[HitSoundPlayer] Initialized");

            _hitsoundVolume = Core.SettingsService.Instance.HitsoundVolume;
            OverrideMapHitsounds = Core.SettingsService.Instance.OverrideMapHitsounds;
            UseSkinHitsounds = Core.SettingsService.Instance.UseSkinHitsounds;

            Core.SettingsService.Instance.SettingChanged += OnSettingChanged;
        }

        /// <summary>
        /// Carga o devuelve desde caché un sample por nombre lógico o archivo personalizado.
        /// </summary>
        public int LoadSample(string fileName) => ResolveSampleEntry(fileName, AudioChannelKind.Hitsound, allowDefaultFallback: UseDefaultFallback).Handle;

        internal PreparedSampleEntry ResolveSampleEntry(string fileName, AudioChannelKind channelKind, bool allowDefaultFallback = true)
        {
            if (!_isInitialized || string.IsNullOrWhiteSpace(fileName))
                return new PreparedSampleEntry(0, SampleLoadStatus.NotFound);

            string normalizedKey = NormalizeLogicalKey(fileName);
            string cacheKey = $"{(int)channelKind}:{normalizedKey}:{(allowDefaultFallback ? 1 : 0)}";

            lock (_sync)
            {
                if (_sampleCache.TryGetValue(cacheKey, out var cached))
                    return cached;

                SampleLookups++;
                bool isHitsound = channelKind == AudioChannelKind.Hitsound;
                string[] searchDirs = isHitsound
                    ? BuildSearchDirectoryOrder(BaseDirectory, SkinDirectory, AppDomain.CurrentDomain.BaseDirectory, UseSkinHitsounds, OverrideMapHitsounds)
                    : BuildSfxSearchDirectoryOrder(SkinDirectory, AppDomain.CurrentDomain.BaseDirectory, UseSkinHitsounds);

                SampleLoadStatus lastStatus = SampleLoadStatus.NotFound;

                for (int d = 0; d < searchDirs.Length; d++)
                {
                    var origin = ClassifyDirectoryOrigin(searchDirs[d]);
                    var attempt = TryLoadFromDirectory(searchDirs[d], fileName, origin);
                    if (attempt.Status == SampleLoadStatus.Loaded)
                    {
                        CacheEntry(cacheKey, attempt);
                        return attempt;
                    }
                    if (attempt.Status == SampleLoadStatus.IntentionalSilence)
                    {
                        // Silencio intencional en skin/mapa: respetar y detener el fallback
                        CacheEntry(cacheKey, attempt);
                        return attempt;
                    }
                    if (attempt.Status != SampleLoadStatus.NotFound)
                        lastStatus = attempt.Status;
                }

                // Fallback al banco predeterminado en memoria si no hubo silencio intencional
                if (allowDefaultFallback)
                {
                    var fallback = LoadOrGetDefaultSample(normalizedKey);
                    if (fallback.Status == SampleLoadStatus.Loaded)
                    {
                        CacheEntry(cacheKey, fallback);
                        return fallback;
                    }
                }

                var miss = new PreparedSampleEntry(0, lastStatus);
                CacheEntry(cacheKey, miss);
                return miss;
            }
        }

        /// <summary>
        /// Resuelve un HitSampleInfo de osu!mania respetando banco (normal/soft/drum),
        /// customIndex (solo en mapa), skin activa y fallback final a normal-* / DefaultSoundBank.
        /// </summary>
        internal PreparedSampleEntry PrepareHitSampleEntry(HitSampleInfo info)
        {
            if (!_isInitialized)
                return new PreparedSampleEntry(0, SampleLoadStatus.NotFound);

            string bank = string.IsNullOrWhiteSpace(info.Bank) ? "normal" : info.Bank.ToLowerInvariant();
            string name = string.IsNullOrWhiteSpace(info.Name) ? "hitnormal" : info.Name.ToLowerInvariant();
            string baseName = $"{bank}-{name}";

            // 1. Si hay customIndex >= 2 y no se sobrescriben hitsounds del mapa, buscar primero en el beatmap
            if (!OverrideMapHitsounds && !string.IsNullOrEmpty(BaseDirectory) && !string.IsNullOrEmpty(info.CustomSampleBank))
            {
                string suffixed = $"{baseName}{info.CustomSampleBank}";
                var mapAttempt = ResolveInSingleDirectory(BaseDirectory, suffixed, SampleOrigin.Beatmap);
                if (mapAttempt.Status == SampleLoadStatus.Loaded || mapAttempt.Status == SampleLoadStatus.IntentionalSilence)
                    return mapAttempt;
            }

            // 2. Resolución estándar (mapa -> skin o skin -> mapa según OverrideMapHitsounds)
            var direct = ResolveSampleEntry(baseName, AudioChannelKind.Hitsound, allowDefaultFallback: false);
            if (direct.Status == SampleLoadStatus.Loaded || direct.Status == SampleLoadStatus.IntentionalSilence)
                return direct;

            // 3. Si el banco era soft o drum y no existe en la skin, intentar normal-{name} en la skin antes del default interno
            if (!bank.Equals("normal", StringComparison.OrdinalIgnoreCase))
            {
                var normalSkin = ResolveSampleEntry($"normal-{name}", AudioChannelKind.Hitsound, allowDefaultFallback: false);
                if (normalSkin.Status == SampleLoadStatus.Loaded || normalSkin.Status == SampleLoadStatus.IntentionalSilence)
                    return normalSkin;
            }

            // 4. Fallback al banco predeterminado en memoria (con su banco real: normal/soft/drum)
            if (UseDefaultFallback)
            {
                var def = ResolveSampleEntry(baseName, AudioChannelKind.Hitsound, allowDefaultFallback: true);
                if (def.Status == SampleLoadStatus.Loaded) return def;
            }

            return new PreparedSampleEntry(0, SampleLoadStatus.NotFound);
        }

        internal int PrepareHitSample(HitSampleInfo info) => PrepareHitSampleEntry(info).Handle;

        /// <summary>
        /// Prepara todos los handles y el volumen efectivo de una nota durante la carga del mapa (0 I/O en gameplay).
        /// Regla de volumen:
        /// - Si OverrideMapHitsounds está activo, o si los samples resueltos provienen de la skin / DefaultSoundBank
        ///   (mapas sin keysounds propios), se usa 1.0f para que HitsoundVolume controle consistentemente tanto
        ///   las notas como las pulsaciones en vacío (evitando que un TimingPoint con Volume=2 apague la skin).
        /// - Si la nota reproduce samples propios del beatmap con OverrideMapHitsounds=false, se respeta SampleVolume.
        /// </summary>
        internal PreparedNoteAudio PrepareNoteAudio(ManiaHitObject note)
        {
            if (!_isInitialized)
                return new PreparedNoteAudio(Array.Empty<int>(), 1f);

            int sampleVolume = 100;
            if (note.Samples != null && note.Samples.Length > 0)
                sampleVolume = Math.Clamp(note.Samples[0].Volume, 5, 100);

            float mapVolMult = sampleVolume / 100f;

            // Archivo personalizado explícito del beatmap (respetando OverrideMapHitsounds)
            if (!OverrideMapHitsounds && !string.IsNullOrWhiteSpace(note.SampleFileName))
            {
                var custom = ResolveSampleEntry(note.SampleFileName, AudioChannelKind.Hitsound, allowDefaultFallback: false);
                if (custom.Status == SampleLoadStatus.Loaded)
                    return new PreparedNoteAudio(new[] { custom.Handle }, custom.Origin == SampleOrigin.Beatmap ? mapVolMult : 1.0f);
                if (custom.Status == SampleLoadStatus.IntentionalSilence)
                    return new PreparedNoteAudio(Array.Empty<int>(), 1.0f);
            }

            if (note.Samples != null && note.Samples.Length > 0)
            {
                var handles = new List<int>(note.Samples.Length);
                bool anyFromBeatmap = false;
                for (int i = 0; i < note.Samples.Length; i++)
                {
                    var entry = PrepareHitSampleEntry(note.Samples[i]);
                    if (entry.Handle != 0 && !handles.Contains(entry.Handle))
                    {
                        handles.Add(entry.Handle);
                        if (entry.Origin == SampleOrigin.Beatmap)
                            anyFromBeatmap = true;
                    }
                }
                float effectiveMult = (!OverrideMapHitsounds && anyFromBeatmap) ? mapVolMult : 1.0f;
                return new PreparedNoteAudio(handles.ToArray(), effectiveMult);
            }

            // Compatibilidad con notas creadas manualmente sin Samples[] poblado
            var fallbackHandles = new List<int>(4);
            int normal = PrepareSample("normal-hitnormal");
            if (normal != 0) fallbackHandles.Add(normal);
            if ((note.HitSound & 2) != 0) { int h = PrepareSample("normal-hitwhistle"); if (h != 0) fallbackHandles.Add(h); }
            if ((note.HitSound & 4) != 0) { int h = PrepareSample("normal-hitfinish"); if (h != 0) fallbackHandles.Add(h); }
            if ((note.HitSound & 8) != 0) { int h = PrepareSample("normal-hitclap"); if (h != 0) fallbackHandles.Add(h); }
            return new PreparedNoteAudio(fallbackHandles.ToArray(), 1.0f);
        }

        internal int PrepareSample(string fileName) => LoadSample(fileName);

        internal int PrepareGameplaySfx(string logicalName) =>
            ResolveSampleEntry(logicalName, AudioChannelKind.GameplaySfx, allowDefaultFallback: UseDefaultFallback).Handle;

        public void Play(string fileName, float? volumeMultiplier = null)
        {
            if (!_isInitialized)
                return;
            int sample = LoadSample(fileName);
            if (sample != 0)
                PlaySampleInternal(sample, AudioChannelKind.Hitsound, volumeMultiplier ?? 1.0f, logFailures: true);
        }

        internal void PlayPreparedSample(int sample, float? volumeMultiplier = null)
        {
            if (_isInitialized && sample != 0)
                PlaySampleInternal(sample, AudioChannelKind.Hitsound, volumeMultiplier ?? 1.0f, logFailures: false);
        }

        internal void PlayPreparedNote(in PreparedNoteAudio noteAudio)
        {
            if (!_isInitialized || noteAudio.Handles == null || noteAudio.Handles.Length == 0)
                return;

            // Si un mismo golpe combina varias capas (p. ej. hitnormal + hitclap + hitfinish),
            // escalar suavemente con 1 / sqrt(n) para mantener energía constante sin picos bruscos.
            float layerScale = noteAudio.Handles.Length > 1 ? 1f / MathF.Sqrt(noteAudio.Handles.Length) : 1f;
            float mult = noteAudio.VolumeMultiplier * layerScale;

            for (int i = 0; i < noteAudio.Handles.Length; i++)
            {
                int h = noteAudio.Handles[i];
                if (h != 0)
                    PlaySampleInternal(h, AudioChannelKind.Hitsound, mult, logFailures: false);
            }
        }

        public void PlayGameplaySfx(string logicalName, float relativeGain = GameplaySfxRelativeGain)
        {
            if (!_isInitialized) return;
            var entry = ResolveSampleEntry(logicalName, AudioChannelKind.GameplaySfx, allowDefaultFallback: UseDefaultFallback);
            if (entry.Status == SampleLoadStatus.IntentionalSilence)
            {
                SilentSuppressedCount++;
                return;
            }
            if (entry.Handle == 0) return;

            int channel = PlaySampleInternal(entry.Handle, AudioChannelKind.GameplaySfx, relativeGain, logFailures: false);
            if (channel != 0)
                _activeGameplaySfxChannel = channel;
        }

        internal void PlayPreparedGameplaySfx(int handle, float relativeGain = GameplaySfxRelativeGain)
        {
            if (!_isInitialized || handle == 0) return;
            int channel = PlaySampleInternal(handle, AudioChannelKind.GameplaySfx, relativeGain, logFailures: false);
            if (channel != 0)
                _activeGameplaySfxChannel = channel;
        }

        public void PlayMetronomeTick(Core.Practice.MetronomeSoundStyle style, Core.Practice.MetronomeTickKind kind, float volume)
        {
            if (!_isInitialized || kind == Core.Practice.MetronomeTickKind.None || volume <= 0.001f) return;
            string name = (style, kind) switch
            {
                (Core.Practice.MetronomeSoundStyle.Woodblock, Core.Practice.MetronomeTickKind.Accent) => "metronome-wood-accent",
                (Core.Practice.MetronomeSoundStyle.Woodblock, Core.Practice.MetronomeTickKind.Beat) => "metronome-wood-beat",
                (Core.Practice.MetronomeSoundStyle.Woodblock, _) => "metronome-wood-sub",
                (Core.Practice.MetronomeSoundStyle.Beep, Core.Practice.MetronomeTickKind.Accent) => "metronome-beep-accent",
                (Core.Practice.MetronomeSoundStyle.Beep, Core.Practice.MetronomeTickKind.Beat) => "metronome-beep-beat",
                (Core.Practice.MetronomeSoundStyle.Beep, _) => "metronome-beep-sub",
                (_, Core.Practice.MetronomeTickKind.Accent) => "metronome-click-accent",
                (_, Core.Practice.MetronomeTickKind.Beat) => "metronome-click-beat",
                _ => "metronome-click-sub"
            };
            PlayGameplaySfx(name, Math.Clamp(volume, 0f, 1f));
        }

        public void PlayCountdownTick(bool isFinalGo, float volume)
        {
            if (!_isInitialized || volume <= 0.001f) return;
            PlayGameplaySfx(isFinalGo ? "countdown-go" : "countdown-tick", Math.Clamp(volume, 0f, 1f));
        }

        public void PlayApplause()
        {
            if (!_isInitialized) return;
            StopApplause();
            var entry = ResolveSampleEntry("applause", AudioChannelKind.GameplaySfx, allowDefaultFallback: UseDefaultFallback);
            if (entry.Status == SampleLoadStatus.IntentionalSilence)
            {
                SilentSuppressedCount++;
                return;
            }
            if (entry.Handle == 0) return;

            int channel = PlaySampleInternal(entry.Handle, AudioChannelKind.GameplaySfx, ApplauseRelativeGain, logFailures: false);
            if (channel != 0)
                _activeApplauseChannel = channel;
        }

        public void StopApplause()
        {
            int ch = _activeApplauseChannel;
            _activeApplauseChannel = 0;
            if (ch != 0)
                Bass.ChannelStop(ch);
        }

        public void StopGameplaySfx()
        {
            int ch = _activeGameplaySfxChannel;
            _activeGameplaySfxChannel = 0;
            if (ch != 0)
                Bass.ChannelStop(ch);
        }

        public void PlayInterfaceSfx(string logicalName, float relativeGain = InterfaceSfxRelativeGain)
        {
            if (!_isInitialized) return;
            var entry = ResolveSampleEntry(logicalName, AudioChannelKind.InterfaceSfx, allowDefaultFallback: UseDefaultFallback);
            if (entry.Status == SampleLoadStatus.IntentionalSilence)
            {
                SilentSuppressedCount++;
                return;
            }
            if (entry.Handle == 0) return;

            PlaySampleInternal(entry.Handle, AudioChannelKind.InterfaceSfx, relativeGain, logFailures: false);
        }

        public void PlayHitsound(int hitsoundType, string? customSampleFile = null, float? volumeMultiplier = null)
        {
            if (!_isInitialized) return;
            if (!string.IsNullOrWhiteSpace(customSampleFile))
            {
                Play(customSampleFile, volumeMultiplier);
                return;
            }

            Play("normal-hitnormal", volumeMultiplier);
            if ((hitsoundType & 2) != 0) Play("normal-hitwhistle", volumeMultiplier);
            if ((hitsoundType & 4) != 0) Play("normal-hitfinish", volumeMultiplier);
            if ((hitsoundType & 8) != 0) Play("normal-hitclap", volumeMultiplier);
        }

        private int PlaySampleInternal(int sample, AudioChannelKind channelKind, float volumeMultiplier, bool logFailures)
        {
            if (sample == 0)
                return 0;

            float baseAmp = AudioVolumeCurve.ToHitsoundAmplitude(_hitsoundVolume);
            float finalVolume = Math.Clamp(baseAmp * Math.Clamp(volumeMultiplier, 0f, 1.25f), 0f, 1f);
            if (finalVolume <= 0.0001f)
            {
                SilentSuppressedCount++;
                return 0;
            }

            // Coalescencia simultánea de acordes (<= 6 ms para el MISMO sample handle en Hitsound)
            // y debounce de UI (20 ms en InterfaceSfx). Nunca bloquea bancos/tipos distintos ni notas consecutivas > 6 ms.
            double windowMs = channelKind switch
            {
                AudioChannelKind.Hitsound => ChordCoalesceWindowMs,
                AudioChannelKind.InterfaceSfx => UiDebounceWindowMs,
                _ => 0.0
            };

            if (windowMs > 0.0)
            {
                long nowTicks = Stopwatch.GetTimestamp();
                if (_lastPlayTicksByHandle.TryGetValue(sample, out long prevTicks))
                {
                    double elapsedMs = (nowTicks - prevTicks) * 1000.0 / Stopwatch.Frequency;
                    if (elapsedMs < windowMs)
                    {
                        CoalescedCount++;
                        return 0;
                    }
                }
                _lastPlayTicksByHandle[sample] = nowTicks;
            }

            int channel = Bass.SampleGetChannel(sample, BassFlags.SampleChannelStream);
            if (channel == 0)
            {
                DroppedCount++;
                if (logFailures)
                    Console.WriteLine($"[HitSoundPlayer] Failed to get sample channel: {Bass.LastError}");
                return 0;
            }

            Bass.ChannelSetAttribute(channel, ChannelAttribute.Volume, finalVolume);
            Bass.ChannelPlay(channel, false);
            PlayedCount++;
            return channel;
        }

        private SampleOrigin ClassifyDirectoryOrigin(string dir)
        {
            if (!string.IsNullOrEmpty(BaseDirectory) && string.Equals(dir, BaseDirectory, StringComparison.OrdinalIgnoreCase))
                return SampleOrigin.Beatmap;
            if (!string.IsNullOrEmpty(SkinDirectory) && string.Equals(dir, SkinDirectory, StringComparison.OrdinalIgnoreCase))
                return SampleOrigin.Skin;
            return SampleOrigin.DefaultBank;
        }

        private PreparedSampleEntry ResolveInSingleDirectory(string directory, string logicalName, SampleOrigin origin)
        {
            string cacheKey = $"dir:{directory}|{logicalName}";
            lock (_sync)
            {
                if (_sampleCache.TryGetValue(cacheKey, out var cached))
                    return cached;

                SampleLookups++;
                var attempt = TryLoadFromDirectory(directory, logicalName, origin);
                CacheEntry(cacheKey, attempt);
                return attempt;
            }
        }

        private PreparedSampleEntry TryLoadFromDirectory(string directory, string rawName, SampleOrigin origin)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                return new PreparedSampleEntry(0, SampleLoadStatus.NotFound);

            if (!TryResolveSafeRelative(directory, rawName, out string basePath))
                return new PreparedSampleEntry(0, SampleLoadStatus.InvalidPath);

            // Si el nombre ya incluye una extensión explícita, probar primero esa ruta exacta
            string ext = Path.GetExtension(basePath);
            if (!string.IsNullOrEmpty(ext))
            {
                if (File.Exists(basePath))
                    return LoadInspectedFile(basePath, origin);
                // Si tenía extensión pero no existía, intentar buscar sin extensión con .wav -> .mp3 -> .ogg
                basePath = basePath[..^ext.Length];
            }

            // Orden oficial osu!stable / osu!lazer: .wav -> .mp3 -> .ogg
            for (int i = 0; i < DefaultSoundBank.SupportedExtensions.Length; i++)
            {
                string candidate = basePath + DefaultSoundBank.SupportedExtensions[i];
                if (File.Exists(candidate))
                    return LoadInspectedFile(candidate, origin);
            }

            return new PreparedSampleEntry(0, SampleLoadStatus.NotFound);
        }

        private PreparedSampleEntry LoadInspectedFile(string fullPath, SampleOrigin origin)
        {
            var status = DefaultSoundBank.InspectAudioFile(fullPath);
            if (status != SampleLoadStatus.Loaded)
            {
                if (status != SampleLoadStatus.IntentionalSilence && _loggedWarnings.Add(fullPath))
                    Console.WriteLine($"[HitSoundPlayer] Skipped '{Path.GetFileName(fullPath)}': {status}");
                return new PreparedSampleEntry(0, status, 0, origin);
            }

            int byteSize = 0;
            try { byteSize = (int)Math.Min(int.MaxValue, new FileInfo(fullPath).Length); } catch { }

            if (_cacheMemoryBytes + byteSize > MaxSampleCacheBytes)
            {
                if (_loggedWarnings.Add("cache-budget"))
                    Console.WriteLine($"[HitSoundPlayer] Sample cache memory budget ({MaxSampleCacheBytes / (1024 * 1024)} MiB) reached; skipping '{Path.GetFileName(fullPath)}'.");
                return new PreparedSampleEntry(0, SampleLoadStatus.FileTooLarge, 0, origin);
            }

            int sample = Bass.SampleLoad(fullPath, 0, 0, SampleConcurrency, BassFlags.SampleOverrideLongestPlaying);
            if (sample == 0)
            {
                var err = Bass.LastError;
                if (_loggedWarnings.Add(fullPath))
                    Console.WriteLine($"[HitSoundPlayer] DecodeError for '{Path.GetFileName(fullPath)}': {err}");
                return new PreparedSampleEntry(0, SampleLoadStatus.DecodeError, 0, origin);
            }

            _cacheMemoryBytes += byteSize;
            return new PreparedSampleEntry(sample, SampleLoadStatus.Loaded, byteSize, origin);
        }

        private PreparedSampleEntry LoadOrGetDefaultSample(string logicalKey)
        {
            if (_defaultCache.TryGetValue(logicalKey, out var existing))
                return existing;

            byte[]? wavBytes = DefaultSoundBank.TryBuildDefaultWav(logicalKey);
            if (wavBytes == null)
            {
                var none = new PreparedSampleEntry(0, SampleLoadStatus.NotFound);
                _defaultCache[logicalKey] = none;
                return none;
            }

            int sample = Bass.SampleLoad(wavBytes, 0, wavBytes.Length, SampleConcurrency, BassFlags.SampleOverrideLongestPlaying);
            var entry = sample != 0
                ? new PreparedSampleEntry(sample, SampleLoadStatus.Loaded, wavBytes.Length, SampleOrigin.DefaultBank)
                : new PreparedSampleEntry(0, SampleLoadStatus.DecodeError);
            _defaultCache[logicalKey] = entry;
            return entry;
        }

        private void CacheEntry(string cacheKey, PreparedSampleEntry entry)
        {
            _sampleCache[cacheKey] = entry;
        }

        internal static bool TryResolveSafeRelative(string rootDirectory, string rawName, out string fullPath)
        {
            fullPath = string.Empty;
            if (string.IsNullOrWhiteSpace(rawName))
                return false;

            string cleaned = rawName.Trim().Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(cleaned) || cleaned.Contains("..", StringComparison.Ordinal))
                return false;

            try
            {
                string rootFull = Path.GetFullPath(rootDirectory);
                string rootWithSep = rootFull.EndsWith(Path.DirectorySeparatorChar) ? rootFull : rootFull + Path.DirectorySeparatorChar;
                string candidate = Path.GetFullPath(Path.Combine(rootFull, cleaned));
                if (!candidate.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                    return false;
                fullPath = candidate;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string NormalizeLogicalKey(string fileName)
        {
            string s = fileName.Trim();
            for (int i = 0; i < DefaultSoundBank.SupportedExtensions.Length; i++)
            {
                if (s.EndsWith(DefaultSoundBank.SupportedExtensions[i], StringComparison.OrdinalIgnoreCase))
                {
                    s = s[..^DefaultSoundBank.SupportedExtensions[i].Length];
                    break;
                }
            }
            return s;
        }

        public void PreloadDefaultHitsounds()
        {
            LoadSample("normal-hitnormal");
            LoadSample("normal-hitwhistle");
            LoadSample("normal-hitfinish");
            LoadSample("normal-hitclap");
        }

        public void ClearCache() => ClearCache(notifyListeners: true);

        private void ClearCache(bool notifyListeners)
        {
            lock (_sync)
            {
                var defaultHandles = new HashSet<int>();
                foreach (var d in _defaultCache.Values)
                    if (d.Handle != 0) defaultHandles.Add(d.Handle);

                var freed = new HashSet<int>();
                foreach (var entry in _sampleCache.Values)
                {
                    if (entry.Handle != 0 && !defaultHandles.Contains(entry.Handle) && freed.Add(entry.Handle))
                        Bass.SampleFree(entry.Handle);
                }

                _sampleCache.Clear();
                _lastPlayTicksByHandle.Clear();
                _loggedWarnings.Clear();
                _cacheMemoryBytes = 0;
            }

            if (notifyListeners) CacheCleared?.Invoke();
            Console.WriteLine("[HitSoundPlayer] Cache cleared");
        }

        internal static string[] BuildSearchDirectoryOrder(string baseDirectory, string skinDirectory,
            string applicationDirectory, bool useSkinHitsounds, bool overrideMapHitsounds)
        {
            var searchDirectories = new List<string>(3);

            if (useSkinHitsounds && overrideMapHitsounds && !string.IsNullOrEmpty(skinDirectory))
                searchDirectories.Add(skinDirectory);
            if (!string.IsNullOrEmpty(baseDirectory))
                searchDirectories.Add(baseDirectory);
            if (useSkinHitsounds && !overrideMapHitsounds && !string.IsNullOrEmpty(skinDirectory))
                searchDirectories.Add(skinDirectory);
            if (!string.IsNullOrEmpty(applicationDirectory))
                searchDirectories.Add(applicationDirectory);

            return searchDirectories.ToArray();
        }

        internal static string[] BuildSfxSearchDirectoryOrder(string skinDirectory, string applicationDirectory, bool useSkinHitsounds)
        {
            var dirs = new List<string>(2);
            if (useSkinHitsounds && !string.IsNullOrEmpty(skinDirectory))
                dirs.Add(skinDirectory);
            if (!string.IsNullOrEmpty(applicationDirectory))
                dirs.Add(applicationDirectory);
            return dirs.ToArray();
        }

        public void Dispose()
        {
            StopApplause();
            StopGameplaySfx();
            ClearCache(notifyListeners: false);
            lock (_sync)
            {
                foreach (var d in _defaultCache.Values)
                {
                    if (d.Handle != 0)
                        Bass.SampleFree(d.Handle);
                }
                _defaultCache.Clear();
            }
            _isInitialized = false;
            Core.SettingsService.Instance.SettingChanged -= OnSettingChanged;
            GC.SuppressFinalize(this);
        }

        ~HitSoundPlayer()
        {
            Dispose();
        }

        private void OnSettingChanged(string key, object? value)
        {
            if (key == nameof(Core.SettingsService.HitsoundVolume) && value is float hitVol)
            {
                HitsoundVolume = hitVol;
                Console.WriteLine($"[HitSoundPlayer] Hitsound volume changed to {hitVol:F2}");
            }

            if (key == nameof(Core.SettingsService.Volume) && value is float vol)
            {
                HitsoundVolume = vol;
            }

            if (key == nameof(Core.SettingsService.Instance.OverrideMapHitsounds) && value is bool overrideHitsounds)
            {
                OverrideMapHitsounds = overrideHitsounds;
                ClearCache();
                Console.WriteLine($"[HitSoundPlayer] OverrideMapHitsounds changed to {overrideHitsounds}");
            }

            if (key == nameof(Core.SettingsService.Instance.UseSkinHitsounds) && value is bool useSkinHitsounds)
            {
                UseSkinHitsounds = useSkinHitsounds;
                ClearCache();
                Console.WriteLine($"[HitSoundPlayer] UseSkinHitsounds changed to {useSkinHitsounds}");
            }
        }
    }
}
