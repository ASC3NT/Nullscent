#nullable enable

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Nullscent.Skin
{
    /// <summary>
    /// Gestiona carga y acceso a elementos de skin (texturas, configuración, animaciones).
    /// Proporciona fallbacks cuando elementos de skin no están disponibles.
    /// Soporta formato de skin osu!stable/lazer para mania.
    /// </summary>
    public class SkinManager : IDisposable
    {
        private readonly GraphicsDevice _graphicsDevice;
        private ManiaSkinDefinition _currentDefinition = null!;
        private ManiaSkinDefinition _internalDefinition = null!;
        private readonly string _internalSkinDirectory;
        private SkinAssetResolver _internalAssets;
        private SkinAssetResolver _assets;
        private bool _highResolutionSkinAssets;
        private Dictionary<Texture2D, ResolvedSkinAsset> _assetInfo = new();
        private Dictionary<string, IReadOnlyList<Texture2D>?> _animationCache = new(StringComparer.OrdinalIgnoreCase);
        private Dictionary<int, ResolvedManiaKeymode> _resolvedKeymodes = new();
        private Dictionary<string, ResolvedNumberSet> _resolvedNumberSets = new(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _reportedDiagnostics = new(StringComparer.OrdinalIgnoreCase);
        private Texture2D? _blankTexture;
        private LegacySkinCompatibilityMode _legacyCompatibilityMode;

        private const string HudNumberCharacters = "0123456789%.,x";

        private sealed class ResolvedNumberSet
        {
            public IReadOnlyDictionary<char, Texture2D?> Glyphs { get; }
            public float MaxLogicalHeight { get; }

            public ResolvedNumberSet(IDictionary<char, Texture2D?> glyphs, float maxLogicalHeight)
            {
                Glyphs = new Dictionary<char, Texture2D?>(glyphs);
                MaxLogicalHeight = maxLogicalHeight;
            }
        }

        private sealed class SkinRuntimeState
        {
            public SkinAssetResolver Assets { get; }
            public SkinAssetResolver InternalAssets { get; }
            public ManiaSkinDefinition Definition { get; }
            public string Directory { get; }
            public SkinValidation? Validation { get; }
            public LegacySkinCompatibilityMode CompatibilityMode { get; }
            public bool HighResolutionSkinAssets { get; }
            public Dictionary<Texture2D, ResolvedSkinAsset> AssetInfo { get; }
            public Dictionary<string, IReadOnlyList<Texture2D>?> AnimationCache { get; }
            public Dictionary<int, ResolvedManiaKeymode> ResolvedKeymodes { get; }
            public Dictionary<string, ResolvedNumberSet> ResolvedNumberSets { get; }
            public HashSet<string> ReportedDiagnostics { get; }

            public SkinRuntimeState(SkinManager manager)
            {
                Assets = manager._assets;
                InternalAssets = manager._internalAssets;
                Definition = manager._currentDefinition;
                Directory = manager.CurrentSkinDirectory;
                Validation = manager.CurrentValidation;
                CompatibilityMode = manager._legacyCompatibilityMode;
                HighResolutionSkinAssets = manager._highResolutionSkinAssets;
                // Activation assigns fresh caches before resolving the candidate.
                // Rollback can then restore the original dictionaries without copying entries.
                AssetInfo = manager._assetInfo;
                AnimationCache = manager._animationCache;
                ResolvedKeymodes = manager._resolvedKeymodes;
                ResolvedNumberSets = manager._resolvedNumberSets;
                ReportedDiagnostics = manager._reportedDiagnostics;
            }
        }

        public ManiaSkinDefinition CurrentDefinition => _currentDefinition;
        public LegacySkinCompatibilityMode LegacyCompatibilityMode => _legacyCompatibilityMode;
        public bool HighResolutionSkinAssets => _highResolutionSkinAssets;
        public string CurrentSkinDirectory { get; private set; } = string.Empty;
        public long Version { get; private set; }
        public event Action<long>? SkinChanged;
        public SkinValidation? CurrentValidation { get; private set; }

#if DEBUG
        internal bool HasResolvedKeymode(int keyCount) => _resolvedKeymodes.ContainsKey(keyCount);
        internal bool HasPreparedNumberPrefix(string prefix) => _resolvedNumberSets.ContainsKey(prefix);
        internal object? GetPreparedNumberPrefixState(string prefix) =>
            _resolvedNumberSets.TryGetValue(prefix, out ResolvedNumberSet? state) ? state : null;

        internal string DescribeResolvedAsset(Texture2D? texture)
        {
            if (texture == null) return "missing";
            if (ReferenceEquals(texture, _blankTexture))
                return $"origin={SkinAssetOrigin.IntentionalBlank} path=_blank gpu={texture.Width}x{texture.Height} logical=1x1";
            if (!_assetInfo.TryGetValue(texture, out ResolvedSkinAsset? asset))
                return $"origin=generated path=<none> gpu={texture.Width}x{texture.Height}";

            return $"origin={asset.Origin} path={asset.ResolvedPath ?? "<generated>"} " +
                   $"source={asset.SourcePixelSize.X:0.##}x{asset.SourcePixelSize.Y:0.##} " +
                   $"gpu={asset.TexturePixelSize.X:0.##}x{asset.TexturePixelSize.Y:0.##} " +
                   $"logical={asset.LogicalSize.X:0.##}x{asset.LogicalSize.Y:0.##} @2x={asset.IsHighResolution}";
        }
#endif

        public SkinManager(GraphicsDevice graphicsDevice)
        {
            _graphicsDevice = graphicsDevice;
            _legacyCompatibilityMode = Core.SettingsService.Instance.LegacySkinCompatibilityMode;
            _highResolutionSkinAssets = Core.SettingsService.Instance.HighResolutionSkins;
            _internalSkinDirectory = Path.Combine(AppContext.BaseDirectory, "Skins", "Bars");
            try { _internalDefinition = NativeSkinAdapter.Load(_internalSkinDirectory); }
            catch (Exception ex)
            {
                Console.WriteLine($"[SkinManager] Built-in manifest unavailable; emergency visuals enabled: {ex.Message}");
                _internalDefinition = CreateEmergencyDefinition();
            }
            _currentDefinition = _internalDefinition;
            _internalAssets = new SkinAssetResolver(graphicsDevice,
                System.IO.Directory.Exists(_internalSkinDirectory) ? _internalSkinDirectory : null,
                _highResolutionSkinAssets);
            _assets = new SkinAssetResolver(graphicsDevice, null, _highResolutionSkinAssets);
            _blankTexture = new Texture2D(graphicsDevice, 1, 1);
            _blankTexture.SetData(new[] { Color.Transparent });
            TryActivateInternal();
        }

        /// <summary>
        /// Carga una skin desde un directorio.
        /// </summary>
        public bool LoadSkin(string skinDirectory)
        {
            return TryActivate(new SkinCatalog(Path.GetDirectoryName(Path.GetFullPath(skinDirectory))!).Validate(skinDirectory));
        }

        public bool TryActivate(SkinValidation validation, Func<bool>? persistSelection = null,
            LegacySkinCompatibilityMode? compatibilityModeOverride = null)
        {
            if (validation.Status == SkinValidity.Invalid) return false;
            SkinAssetResolver? candidate = null;
            try
            {
                LegacySkinCompatibilityMode candidateCompatibilityMode = compatibilityModeOverride ?? _legacyCompatibilityMode;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                ManiaSkinDefinition definition;
                if (validation.IsNative)
                    definition = validation.Definition ?? NativeSkinAdapter.Load(validation.Directory);
                else if (validation.Config != null)
                    definition = LegacyManiaSkinAdapter.Decode(validation.Config, validation.Directory, candidateCompatibilityMode);
                else
                    definition = SkinSourceDecoder.Load(validation.Directory, out _, candidateCompatibilityMode);

                double definitionMs = sw.Elapsed.TotalMilliseconds;
                candidate = new SkinAssetResolver(_graphicsDevice, validation.Directory, _highResolutionSkinAssets);
                PredecodeSkinAssets(candidate, definition);
                double preparedMs = sw.Elapsed.TotalMilliseconds;

                // Pre-resolve UI/menu overlays only; Mania keymode animations and HUD glyphs
                // are prepared eagerly inside TryCommitActivation without uploading unused static duplicates.
                foreach (string name in new[] { "cursor", "cursortrail", "cursormiddle", "pause-overlay", "pause-continue", "pause-retry", "pause-back", "fail-background" })
                    candidate.Resolve(name);
                SkinAssetResolver preparedAssets = candidate;
                candidate = null;
                bool committed = TryCommitActivation(preparedAssets, definition, validation.Directory, validation,
                    candidateCompatibilityMode, persistSelection);
                if (committed)
                {
                    double totalMs = sw.Elapsed.TotalMilliseconds;
                    double vramMiB = _assets.UploadedVramBytes / (1024.0 * 1024.0);
                    Console.WriteLine(FormattableString.Invariant(
                        $"[Perf] SkinManager.TryActivate({Path.GetFileName(validation.Directory)}): definition={definitionMs:F1}ms, predecode={preparedMs - definitionMs:F1}ms, uploadAndCommit={totalMs - preparedMs:F1}ms, total={totalMs:F1}ms, vram={vramMiB:F1}MiB"));
                }
                return committed;
            }
            catch (Exception ex)
            {
                validation.Errors.Add($"No se pudo preparar la skin: {ex.Message}");
                candidate?.Dispose();
                return false;
            }
        }

        public bool TrySetLegacyCompatibilityMode(LegacySkinCompatibilityMode compatibilityMode, Func<bool>? persistSelection = null)
        {
            if (_legacyCompatibilityMode == compatibilityMode) return true;

            if (_currentDefinition.Provider != SkinProviderKind.OsuLegacy || string.IsNullOrWhiteSpace(CurrentSkinDirectory))
            {
                bool persisted;
                try { persisted = persistSelection?.Invoke() ?? true; }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SkinManager] Could not persist legacy compatibility mode: {ex.Message}");
                    return false;
                }

                if (!persisted) return false;
                _legacyCompatibilityMode = compatibilityMode;
                return true;
            }

            string root = Path.GetDirectoryName(Path.GetFullPath(CurrentSkinDirectory))!;
            var validation = new SkinCatalog(root, compatibilityMode: compatibilityMode)
                .Validate(CurrentSkinDirectory, compatibilityMode);
            return TryActivate(validation, persistSelection, compatibilityMode);
        }

        /// <summary>
        /// Rebuilds both the selected skin provider and the internal fallback provider
        /// with the requested @2x preference, then publishes the preference through the
        /// activation transaction.
        /// </summary>
        public bool TrySetHighResolutionSkinAssets(bool preferHighResolution, Func<bool>? persistPreference = null)
        {
            if (preferHighResolution == _highResolutionSkinAssets)
            {
                try { return persistPreference?.Invoke() ?? true; }
                catch (Exception ex)
                {
                    Console.WriteLine($"[SkinManager] Could not persist high-resolution skin setting: {ex.Message}");
                    return false;
                }
            }

            SkinAssetResolver? candidateAssets = null;
            SkinAssetResolver? candidateInternalAssets = null;
            try
            {
                candidateInternalAssets = new SkinAssetResolver(_graphicsDevice,
                    Directory.Exists(_internalSkinDirectory) ? _internalSkinDirectory : null, preferHighResolution);
                candidateAssets = string.IsNullOrWhiteSpace(CurrentSkinDirectory)
                    ? candidateInternalAssets
                    : new SkinAssetResolver(_graphicsDevice, CurrentSkinDirectory, preferHighResolution);

                // Use the same frame preference and parallel decoding as initial activation.
                if (!ReferenceEquals(candidateAssets, candidateInternalAssets))
                    PredecodeSkinAssets(candidateAssets, _currentDefinition);

                SkinAssetResolver preparedAssets = candidateAssets;
                SkinAssetResolver preparedInternalAssets = candidateInternalAssets;
                candidateAssets = null;
                candidateInternalAssets = null;
                SkinValidation? validation = CurrentValidation;
                string[] previousWarnings = validation?.Warnings.ToArray() ?? Array.Empty<string>();
                string[] previousErrors = validation?.Errors.ToArray() ?? Array.Empty<string>();
                SkinDiagnostic[] previousDiagnostics = validation?.Diagnostics.ToArray() ?? Array.Empty<SkinDiagnostic>();
                SkinValidity? previousValidationStatus = validation?.Status;
                bool committed = TryCommitActivation(preparedAssets, _currentDefinition, CurrentSkinDirectory, validation,
                    _legacyCompatibilityMode, persistPreference, preparedInternalAssets, preferHighResolution);
                if (!committed && validation != null)
                {
                    validation.Warnings.Clear();
                    validation.Warnings.AddRange(previousWarnings);
                    validation.Errors.Clear();
                    validation.Errors.AddRange(previousErrors);
                    validation.Diagnostics.Clear();
                    validation.Diagnostics.AddRange(previousDiagnostics);
                    if (previousValidationStatus.HasValue)
                        validation.Status = previousValidationStatus.Value;
                }
                return committed;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SkinManager] Could not prepare high-resolution skin assets: {ex.Message}");
                candidateAssets?.Dispose();
                candidateInternalAssets?.Dispose();
                return false;
            }
        }

        /// <summary>
        /// Descarga la skin actual y libera recursos.
        /// </summary>
        public void UnloadSkin()
        {
            TryActivateInternal();
        }

        public bool TryActivateInternal(Func<bool>? persistSelection = null)
        {
            return TryCommitActivation(_internalAssets, _internalDefinition, string.Empty, null,
                _legacyCompatibilityMode, persistSelection);
        }

        private bool TryCommitActivation(SkinAssetResolver candidate, ManiaSkinDefinition definition,
            string directory, SkinValidation? validation, LegacySkinCompatibilityMode compatibilityMode,
            Func<bool>? persistSelection, SkinAssetResolver? candidateInternalAssets = null,
            bool? highResolutionSkinAssets = null)
        {
            var previous = new SkinRuntimeState(this);
            _assets = candidate;
            if (candidateInternalAssets != null)
                _internalAssets = candidateInternalAssets;
            if (highResolutionSkinAssets.HasValue)
                _highResolutionSkinAssets = highResolutionSkinAssets.Value;
            _currentDefinition = definition;
            if (definition.Provider == SkinProviderKind.OsuLegacy)
                _legacyCompatibilityMode = compatibilityMode;
            CurrentSkinDirectory = directory;
            CurrentValidation = validation;

            try
            {
                ClearResolvedState();
                // Prepare every supported keymode in the activation transaction (reusing parallel pre-decoded
                // and cached textures so Draw() never touches disk or allocates Texture2D).
                for (int keyCount = 1; keyCount <= 18; keyCount++)
                    GetResolvedKeymode(keyCount);
                PrepareHudAssets();

                if (validation != null) AppendResolverDiagnostics(candidate, validation);

                bool persisted;
                try { persisted = persistSelection?.Invoke() ?? true; }
                catch (Exception ex)
                {
                    validation?.Errors.Add(ex.Message);
                    persisted = false;
                }

                if (!persisted)
                {
                    validation?.Errors.Add("No se pudo guardar la selección; se conservó la skin anterior.");
                    RestoreRuntimeState(previous, candidate, candidateInternalAssets);
                    return false;
                }

                Version++;
                NotifySkinChanged();
                var replacedResolvers = new HashSet<SkinAssetResolver>();
                if (!ReferenceEquals(previous.Assets, _assets) && !ReferenceEquals(previous.Assets, _internalAssets)
                    && replacedResolvers.Add(previous.Assets))
                    DisposeResolver(previous.Assets, "Previous skin");
                if (!ReferenceEquals(previous.InternalAssets, _internalAssets) && !ReferenceEquals(previous.InternalAssets, _assets)
                    && replacedResolvers.Add(previous.InternalAssets))
                    DisposeResolver(previous.InternalAssets, "Previous internal fallback");
                return true;
            }
            catch (Exception ex)
            {
                validation?.Errors.Add($"No se pudo resolver la skin: {ex.Message}");
                Console.WriteLine($"[SkinManager] Candidate skin resolution failed: {ex.Message}");
                RestoreRuntimeState(previous, candidate, candidateInternalAssets);
                return false;
            }
        }

        private void ClearResolvedState()
        {
            _assetInfo = new Dictionary<Texture2D, ResolvedSkinAsset>();
            _animationCache = new Dictionary<string, IReadOnlyList<Texture2D>?>(StringComparer.OrdinalIgnoreCase);
            _resolvedKeymodes = new Dictionary<int, ResolvedManiaKeymode>();
            _resolvedNumberSets = new Dictionary<string, ResolvedNumberSet>(StringComparer.OrdinalIgnoreCase);
            _reportedDiagnostics = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        private void RestoreRuntimeState(SkinRuntimeState state, SkinAssetResolver failedAssets,
            SkinAssetResolver? failedInternalAssets)
        {
            _assets = state.Assets;
            _internalAssets = state.InternalAssets;
            _currentDefinition = state.Definition;
            CurrentSkinDirectory = state.Directory;
            CurrentValidation = state.Validation;
            _legacyCompatibilityMode = state.CompatibilityMode;
            _highResolutionSkinAssets = state.HighResolutionSkinAssets;

            _assetInfo = state.AssetInfo;
            _animationCache = state.AnimationCache;
            _resolvedKeymodes = state.ResolvedKeymodes;
            _resolvedNumberSets = state.ResolvedNumberSets;
            _reportedDiagnostics = state.ReportedDiagnostics;

            var disposed = new HashSet<SkinAssetResolver>();
            if (!ReferenceEquals(failedAssets, state.Assets) && !ReferenceEquals(failedAssets, state.InternalAssets)
                && disposed.Add(failedAssets))
            {
                DisposeResolver(failedAssets, "Candidate skin");
            }
            if (failedInternalAssets != null && !ReferenceEquals(failedInternalAssets, state.Assets)
                && !ReferenceEquals(failedInternalAssets, state.InternalAssets) && disposed.Add(failedInternalAssets))
                DisposeResolver(failedInternalAssets, "Candidate internal fallback");
        }

        private static void DisposeResolver(SkinAssetResolver resolver, string description)
        {
            try { resolver.Dispose(); }
            catch (Exception ex) { Console.WriteLine($"[SkinManager] {description} cleanup failed: {ex.Message}"); }
        }

        private void NotifySkinChanged()
        {
            if (SkinChanged == null) return;
            foreach (Action<long> handler in SkinChanged.GetInvocationList())
            {
                try { handler(Version); }
                catch (Exception ex) { Console.WriteLine($"[SkinManager] SkinChanged subscriber failed: {ex.Message}"); }
            }
        }

        private void PrepareHudAssets()
        {
            foreach (string asset in new[] { "scorebar-bg", "scorebar-bg-mania", "scorebar-marker", "scorebar-ki",
                         "scorebar-kidanger", "scorebar-kidanger2", "cursor", "cursortrail", "cursormiddle",
                         "pause-overlay", "pause-continue", "pause-retry", "pause-back", "hitlighting" })
                ResolveAsset(asset);
            GetAnimation("scorebar-colour");
            if (_currentDefinition.UsesStableLegacyUnits)
                GetAnimationFromProvider(_assets, "scorebar-colour-mania");
            // Preload play-skip here so Frame 1 of ManiaGameplayScreen.Draw() never stalls on PNG decoding.
            GetAnimation("play-skip");

            foreach (string prefix in new[] { "score", "default", _currentDefinition.ScorePrefix, _currentDefinition.ComboPrefix }
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(prefix)) continue;
                var glyphs = new Dictionary<char, Texture2D?>();
                float maxHeight = 0f;
                foreach (char character in HudNumberCharacters)
                {
                    Texture2D? texture = ResolveAsset(NumberGlyphAssetName(prefix, character)).Texture;
                    if (texture == null && prefix.Equals("default", StringComparison.OrdinalIgnoreCase))
                        texture = ResolveAsset(NumberGlyphAssetName("score", character)).Texture;
                    if (texture == null && character == ',')
                        texture = ResolveAsset(NumberGlyphAssetName(prefix, '.')).Texture;
                    if (texture == null && character == '%')
                        texture = ResolveAsset(NumberGlyphAssetName("score", character)).Texture;
                    glyphs[character] = texture;
                    if (texture != null)
                        maxHeight = Math.Max(maxHeight, GetLogicalSize(texture).Y);
                }
                _resolvedNumberSets[prefix] = new ResolvedNumberSet(glyphs, maxHeight);
            }
        }

        private static void PredecodeSkinAssets(SkinAssetResolver resolver, ManiaSkinDefinition definition)
        {
            var standardAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "cursor", "cursortrail", "cursormiddle", "pause-overlay", "pause-continue", "pause-retry", "pause-back",
                "fail-background", "scorebar-bg", "scorebar-bg-mania", "scorebar-marker", "scorebar-ki",
                "scorebar-kidanger", "scorebar-kidanger2", "hitlighting",
                "ranking-X", "ranking-S", "ranking-A", "ranking-B", "ranking-C", "ranking-D"
            };

            foreach (string name in SkinCatalog.ReferencedImages(definition))
                standardAssets.Add(name);

            foreach (string prefix in new[] { "score", "default", definition.ScorePrefix, definition.ComboPrefix }
                         .Where(p => !string.IsNullOrWhiteSpace(p))
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                foreach (char c in HudNumberCharacters)
                    standardAssets.Add(NumberGlyphAssetName(prefix, c));
            }

            // Discover multi-frame HUD animations up-front so they decode in parallel (never sequentially on the main thread).
            // For large HUD animations (>12 frames, e.g. 120-frame scorebar-colour or 30-frame fullscreen play-skip),
            // prefer 1x frames when available to avoid multi-hundred-MiB @2x VRAM bloat and software ResizeBilinear stalls,
            // while preserving exact LogicalSize.
            void PredecodeHudAnimation(string baseName)
            {
                var frames = new List<string>();
                for (int i = 0; i < 1000; i++)
                {
                    string frameName = SkinAssetResolver.AnimationFrameName(baseName, i);
                    if (!resolver.HasAnyCandidateFile(frameName)) break;
                    frames.Add(frameName);
                }
                if (frames.Count > 12)
                    resolver.PredecodeParallel(frames, preferStandardOverHd: true);
                else if (frames.Count > 0)
                    resolver.PredecodeParallel(frames);
                else
                    standardAssets.Add(baseName);
            }

            PredecodeHudAnimation("scorebar-colour");
            if (definition.UsesStableLegacyUnits)
                PredecodeHudAnimation("scorebar-colour-mania");
            PredecodeHudAnimation("play-skip");

            resolver.PredecodeParallel(standardAssets);
        }

        private static string NumberGlyphAssetName(string prefix, char character)
        {
            string suffix = character switch
            {
                '%' => "percent",
                '.' => "dot",
                ',' => "comma",
                _ => character.ToString()
            };
            return $"{prefix}-{suffix}";
        }

        public ResolvedSkinAsset ResolveAsset(string fileName)
        {
            var asset = _assets.Resolve(fileName);
            if (asset.Texture == null && asset.Origin != SkinAssetOrigin.IntentionalBlank)
            {
                ResolvedSkinAsset fallback = _internalAssets.Resolve(fileName);
                if (fallback.Texture != null)
                    asset = new ResolvedSkinAsset
                    {
                        Texture = fallback.Texture,
                        ResolvedPath = fallback.ResolvedPath,
                        LogicalSize = fallback.LogicalSize,
                        SourcePixelSize = fallback.SourcePixelSize,
                        TexturePixelSize = fallback.TexturePixelSize,
                        Origin = SkinAssetOrigin.Internal,
                        IsHighResolution = fallback.IsHighResolution
                    };
            }
            if (asset.Texture != null) _assetInfo[asset.Texture] = asset;
            return asset;
        }

        public bool HasTextureFile(string fileName) => _assets.HasFile(fileName);
        public Texture2D? GetTexture(string fileName) => ResolveAsset(fileName).Texture;
        public Vector2 GetLogicalSize(Texture2D texture) => _assetInfo.TryGetValue(texture, out var asset)
            ? asset.LogicalSize : new Vector2(texture.Width, texture.Height);
        internal bool IsIntentionalBlank(Texture2D texture) =>
            ReferenceEquals(texture, _blankTexture) ||
            (_assetInfo.TryGetValue(texture, out var asset) && asset.Origin == SkinAssetOrigin.IntentionalBlank);
        /// <summary>
        /// Resolves an exact animation name from the active provider, then the internal provider.
        /// Semantic alternatives such as hold head-to-note fallback are handled by the resolved-keymode cascade.
        /// </summary>
        public IReadOnlyList<Texture2D>? GetAnimation(string fileName)
        {
            IReadOnlyList<Texture2D>? active = GetAnimationFromProvider(_assets, fileName);
            if (active != null || ReferenceEquals(_assets, _internalAssets)) return active;
            return GetAnimationFromProvider(_internalAssets, fileName);
        }

        private IReadOnlyList<Texture2D>? GetAnimationFromProvider(SkinAssetResolver provider, string fileName)
        {
            string providerKey = ReferenceEquals(provider, _internalAssets) ? "internal" : "active";
            string cacheKey = $"{providerKey}:{fileName}";
            if (_animationCache.TryGetValue(cacheKey, out var cachedAnimation))
                return cachedAnimation;

            IReadOnlyList<Texture2D>? frames = LoadAnimationFrom(provider, fileName);
            _animationCache[cacheKey] = frames;
            return frames;
        }

        private IReadOnlyList<Texture2D>? LoadAnimationFrom(SkinAssetResolver provider, string fileName)
        {
            var frames = new List<Texture2D>();
            for (int i = 0; i < 1000; i++)
            {
                ResolvedSkinAsset frame = provider.Resolve(SkinAssetResolver.AnimationFrameName(fileName, i));
                if (frame.Texture == null) break;
                RememberResolvedAsset(provider, frame);
                frames.Add(frame.Texture);
            }
            if (frames.Count > 0) return Array.AsReadOnly(frames.ToArray());

            ResolvedSkinAsset single = provider.Resolve(fileName);
            if (single.Texture == null) return null;
            RememberResolvedAsset(provider, single);
            return Array.AsReadOnly(new[] { single.Texture });
        }

        private void RememberResolvedAsset(SkinAssetResolver provider, ResolvedSkinAsset asset)
        {
            if (asset.Texture == null) return;
            if (ReferenceEquals(provider, _internalAssets) && asset.Origin == SkinAssetOrigin.Skin)
            {
                asset = new ResolvedSkinAsset
                {
                    Texture = asset.Texture,
                    ResolvedPath = asset.ResolvedPath,
                    LogicalSize = asset.LogicalSize,
                    SourcePixelSize = asset.SourcePixelSize,
                    TexturePixelSize = asset.TexturePixelSize,
                    Origin = SkinAssetOrigin.Internal,
                    IsHighResolution = asset.IsHighResolution
                };
            }
            _assetInfo[asset.Texture] = asset;
        }

        public ManiaKeymodeDefinition GetManiaProfile(int keyCount)
        {
            if (_currentDefinition.Keymodes.TryGetValue(keyCount, out var active)) return active;
            if (_internalDefinition.Keymodes.TryGetValue(keyCount, out var fallback)) return fallback;
            return CreateFallbackMode(keyCount);
        }

        /// <summary>
        /// Returns the immutable per-keymode animation and asset snapshot. Activation
        /// materializes every supported keycount before publishing SkinChanged, so
        /// gameplay draw calls normally only read this cache.
        /// </summary>
        public ResolvedManiaKeymode GetResolvedKeymode(int keyCount)
        {
            if (_resolvedKeymodes.TryGetValue(keyCount, out var cached)) return cached;
            ManiaKeymodeDefinition profile;
            bool internalOnly = !_currentDefinition.Keymodes.TryGetValue(keyCount, out profile!);
            if (internalOnly)
                profile = _internalDefinition.Keymodes.TryGetValue(keyCount, out var fallback)
                    ? fallback : CreateFallbackMode(keyCount);
            ManiaSkinDefinition sourceDefinition = internalOnly ? _internalDefinition : _currentDefinition;
            bool legacyLightingIsOptional = sourceDefinition.Provider == SkinProviderKind.OsuLegacy;
            int generalAnimationFramerate = sourceDefinition.AnimationFramerate ?? -1;
            ManiaKeymodeDefinition internalProfile = GetInternalProfile(keyCount);

            var lanes = new List<ResolvedManiaLane>(profile.Lanes.Count);
            for (int i = 0; i < profile.Lanes.Count; i++)
            {
                ManiaLaneDefinition lane = profile.Lanes[i];
                ManiaLaneDefinition internalLane = internalProfile.Lanes.Count > 0
                    ? internalProfile.Lanes[i % internalProfile.Lanes.Count] : new ManiaLaneDefinition();
                string? noteName = First(lane.NoteAsset, profile.NoteStyle.Asset);
                var note = ResolveAnimationCascade("note", profile.NoteStyle.FramesPerSecond ?? 60, internalOnly,
                    new[] { noteName }, new[] { internalLane.NoteAsset, internalProfile.NoteStyle.Asset },
                    profile.NoteStyle.Timing, profile.NoteStyle.Animate);

                string? receptorName = First(lane.ReceptorAsset, profile.ReceptorStyle.Asset);
                var receptor = ResolveAnimationCascade("receptor", profile.ReceptorStyle.FramesPerSecond ?? generalAnimationFramerate, internalOnly,
                    new[] { receptorName }, new[] { internalLane.ReceptorAsset, internalProfile.ReceptorStyle.Asset },
                    profile.ReceptorStyle.Timing, profile.ReceptorStyle.Animate);
                string? pressedName = First(lane.PressedReceptorAsset, profile.ReceptorStyle.PressedAsset);
                var pressed = ResolveAnimationCascade("pressed receptor", profile.ReceptorStyle.FramesPerSecond ?? generalAnimationFramerate, internalOnly,
                    new[] { pressedName, receptorName },
                    new[] { internalLane.PressedReceptorAsset, internalProfile.ReceptorStyle.PressedAsset,
                        internalLane.ReceptorAsset, internalProfile.ReceptorStyle.Asset },
                    profile.ReceptorStyle.Timing, profile.ReceptorStyle.Animate) ?? receptor;

                string? conventionalSuffix = sourceDefinition.Provider == SkinProviderKind.OsuLegacy
                    ? LegacyManiaSkinAdapter.ResolveLegacyColumnSuffix(profile.KeyCount, i, 0) : null;
                string? conventionalNote = conventionalSuffix != null ? $"mania-note{conventionalSuffix}" : null;
                string? conventionalHead = conventionalSuffix != null ? $"mania-note{conventionalSuffix}H" : null;
                string? conventionalBody = conventionalSuffix != null ? $"mania-note{conventionalSuffix}L" : null;
                string? conventionalTail = conventionalSuffix != null ? $"mania-note{conventionalSuffix}T" : null;

                string? headName = First(lane.LongHeadAsset, profile.LongHeadStyle.Asset);
                var head = ResolveAnimationCascade("hold head", profile.LongHeadStyle.FramesPerSecond ?? 60, internalOnly,
                    new[] { headName, conventionalHead, noteName, conventionalNote },
                    new[] { internalLane.LongHeadAsset, internalProfile.LongHeadStyle.Asset,
                        internalLane.NoteAsset, internalProfile.NoteStyle.Asset },
                    profile.LongHeadStyle.Timing, profile.LongHeadStyle.Animate) ?? note;
                string? bodyName = First(lane.LongBodyAsset, profile.LongBodyStyle.Asset);
                var body = ResolveAnimationCascade("hold body", profile.LongBodyStyle.FramesPerSecond ?? 30, internalOnly,
                    new[] { bodyName, conventionalBody }, new[] { internalLane.LongBodyAsset, internalProfile.LongBodyStyle.Asset },
                    profile.LongBodyStyle.Timing, profile.LongBodyStyle.Animate);
                string? tailName = First(lane.LongTailAsset, profile.LongTailStyle.Asset);
                var tail = ResolveAnimationCascade("hold tail", profile.LongTailStyle.FramesPerSecond ?? 60, internalOnly,
                    new[] { tailName, conventionalTail, headName, conventionalHead, noteName, conventionalNote },
                    new[] { internalLane.LongTailAsset, internalProfile.LongTailStyle.Asset,
                        internalLane.LongHeadAsset, internalProfile.LongHeadStyle.Asset,
                        internalLane.NoteAsset, internalProfile.NoteStyle.Asset },
                    profile.LongTailStyle.Timing, profile.LongTailStyle.Animate) ?? head;

                string? lightAsset = profile.LightingNoteAsset;
                string? holdLightAsset = profile.LightingHoldAsset;
                // LightFramePerSecond belongs to StageLight. Note/hold lighting
                // uses its normalized timing policy, separate from General.
                var noteLight = ResolveAnimationCascade("note lighting", 60, internalOnly,
                    new[] { lightAsset }, legacyLightingIsOptional ? Array.Empty<string?>() : new[] { internalProfile.LightingNoteAsset },
                    profile.NoteLightingTiming);
                var holdLight = ResolveAnimationCascade("hold lighting", 60, internalOnly,
                    new[] { holdLightAsset }, legacyLightingIsOptional ? Array.Empty<string?>() : new[] { internalProfile.LightingHoldAsset },
                    profile.HoldLightingTiming);
                lanes.Add(new ResolvedManiaLane(lane, note, receptor, pressed, head, body, tail, noteLight, holdLight,
                    ResolvedLaneFlips.Create(profile, i)));
            }

            var stage = new Dictionary<string, ResolvedSkinAnimation>(StringComparer.OrdinalIgnoreCase);
            foreach (string part in new[] { "left", "right", "bottom", "hint", "light" })
            {
                profile.StageAssets.TryGetValue(part, out string? configured);
                internalProfile.StageAssets.TryGetValue(part, out string? internalName);
                int frameRate = part.Equals("light", StringComparison.OrdinalIgnoreCase)
                    ? profile.LightFramesPerSecond : generalAnimationFramerate;
                var fallbackNames = legacyLightingIsOptional && part == "light"
                    ? Array.Empty<string?>() : new[] { internalName };
                ResolvedSkinAnimation? animation = ResolveAnimationCascade($"stage {part}", frameRate, internalOnly,
                    new[] { configured }, fallbackNames, animated: !profile.StageAssetAnimations.TryGetValue(part, out bool animate) || animate);
                if (animation != null) stage[part] = animation;
            }

            var judgements = new Dictionary<string, ResolvedSkinAnimation>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in new[] { "Hit0", "Hit50", "Hit100", "Hit200", "Hit300", "Hit300g" })
            {
                string? configured = profile.JudgementAssets.TryGetValue(key, out string? hit) ? hit : null;
                string suffix = key[3..];
                string? internalName = internalProfile.JudgementAssets.TryGetValue(key, out string? internalHit)
                    ? internalHit : null;
                var activeNames = sourceDefinition.Provider == SkinProviderKind.OsuLegacy
                    ? LegacyManiaSkinAdapter.JudgementCandidates(configured, suffix) : new[] { configured };
                var animation = ResolveAnimationCascade($"judgement {suffix}", profile.JudgementFramesPerSecond, internalOnly,
                    activeNames, new[] { internalName }, profile.JudgementTiming);
                if (animation != null) judgements[suffix] = animation;
            }

            var result = new ResolvedManiaKeymode(profile, lanes, stage, judgements, sourceDefinition.Provider);
            _resolvedKeymodes[keyCount] = result;
            return result;
        }

        public SkinSpriteMetrics GetSpriteMetrics(int keyCount, int columnIndex, string part)
        {
            ResolvedManiaKeymode mode = GetResolvedKeymode(keyCount);
            ManiaLaneDefinition lane = mode.Lanes[Math.Clamp(columnIndex, 0, mode.Lanes.Count - 1)].Definition;
            SpriteStyleDefinition style = part switch
            {
                "receptor" => mode.Definition.ReceptorStyle,
                "head" => mode.Definition.LongHeadStyle,
                "body" => mode.Definition.LongBodyStyle,
                "tail" => mode.Definition.LongTailStyle,
                _ => mode.Definition.NoteStyle
            };
            float widthRatio = part switch
            {
                "note" => lane.NoteWidthRatio ?? style.LaneWidthRatio,
                "receptor" => lane.ReceptorWidthRatio ?? style.LaneWidthRatio,
                "body" => lane.HoldBodyWidthRatio ?? style.LaneWidthRatio,
                _ => style.LaneWidthRatio
            };
            return new SkinSpriteMetrics(widthRatio, style.HeightMode, style.HeightValue,
                mode.Definition.NoteHeightReferenceWidth ?? 0f, style.OffsetXRatio, style.OffsetY, style.FramesPerSecond);
        }

        private ResolvedSkinAnimation? ResolveAnimationCascade(string role, int fps, bool internalOnly,
            IEnumerable<string?> activeNames, IEnumerable<string?> internalNames,
            AnimationTimingDefinition? timing = null, bool animated = true)
        {
            ResolvedSkinAnimation? resolved;
            if (internalOnly)
            {
                resolved = SkinAssetCascade.FirstResolved(
                    name => ResolveAnimationFromProvider(_internalAssets, name, fps, timing, animated), internalNames);
            }
            else
            {
                resolved = SkinAssetCascade.Resolve(
                    name => ResolveAnimationFromProvider(_assets, name, fps, timing, animated), activeNames,
                    name => ResolveAnimationFromProvider(_internalAssets, name, fps, timing, animated), internalNames);
            }

            if (!internalOnly && resolved?.FirstFrame != null && _assetInfo.TryGetValue(resolved.FirstFrame, out ResolvedSkinAsset? info)
                && info.Origin == SkinAssetOrigin.Internal)
            {
                string request = First(activeNames.ToArray()) ?? role;
                string fallbackName = First(internalNames.ToArray()) ?? "(sin candidato interno)";
                string key = $"{_currentDefinition.Id}:{role}:{request}->{fallbackName}";
                if (_reportedDiagnostics.Add(key))
                {
                    Console.WriteLine($"[Skin] Fallback visual usado: {request} -> proveedor interno/{fallbackName}.");
                    var diagnostic = new SkinDiagnostic(SkinDiagnosticKind.FallbackUsed,
                        SkinDiagnosticSeverity.Information,
                        $"The {role} component '{request}' uses internal fallback '{fallbackName}'.", Asset: request);
                    if (CurrentValidation != null && !CurrentValidation.Diagnostics.Contains(diagnostic))
                        CurrentValidation.Diagnostics.Add(diagnostic);
                }
            }

            return resolved;
        }

        private static void AppendResolverDiagnostics(SkinAssetResolver resolver, SkinValidation validation)
        {
            foreach (string warning in resolver.Warnings)
            {
                if (!validation.Warnings.Contains(warning, StringComparer.OrdinalIgnoreCase))
                    validation.Warnings.Add(warning);

                SkinDiagnosticKind kind = warning.StartsWith("@2x variant", StringComparison.Ordinal)
                    ? SkinDiagnosticKind.MalformedHighResolutionPair
                    : SkinDiagnosticKind.AssetLoadFailure;
                var diagnostic = new SkinDiagnostic(kind, SkinDiagnosticSeverity.Warning, warning,
                    Asset: warning.StartsWith("@2x variant", StringComparison.Ordinal) ? null : GetWarningAssetName(warning));
                if (!validation.Diagnostics.Contains(diagnostic)) validation.Diagnostics.Add(diagnostic);
            }
            if (resolver.Warnings.Count > 0) validation.Status = SkinValidity.Partial;
        }

        private static string? GetWarningAssetName(string warning)
        {
            const string prefix = "No se pudo cargar ";
            if (!warning.StartsWith(prefix, StringComparison.Ordinal)) return null;
            int separator = warning.IndexOf(':', prefix.Length);
            return separator > prefix.Length ? warning[prefix.Length..separator] : warning[prefix.Length..];
        }

        private ResolvedSkinAnimation? ResolveAnimationFromProvider(SkinAssetResolver provider, string fileName,
            int fps, AnimationTimingDefinition? timing, bool animated)
        {
            if (string.Equals(fileName, "_blank", StringComparison.OrdinalIgnoreCase))
                return _blankTexture == null ? null : new ResolvedSkinAnimation(new[] { _blankTexture }, fps, timing);

            if (!animated)
            {
                ResolvedSkinAsset asset = provider.Resolve(fileName);
                if (asset.Texture == null) return null;
                RememberResolvedAsset(provider, asset);
                return new ResolvedSkinAnimation(new[] { asset.Texture }, fps, timing);
            }

            IReadOnlyList<Texture2D>? frames = GetAnimationFromProvider(provider, fileName);
            return frames == null ? null : new ResolvedSkinAnimation(frames, fps, timing);
        }

        private ResolvedSkinAsset ResolveFromInternal(string name)
        {
            ResolvedSkinAsset asset = _internalAssets.Resolve(name);
            if (asset.Texture != null)
            {
                asset = new ResolvedSkinAsset
                {
                    Texture = asset.Texture, LogicalSize = asset.LogicalSize,
                    ResolvedPath = asset.ResolvedPath,
                    SourcePixelSize = asset.SourcePixelSize, TexturePixelSize = asset.TexturePixelSize,
                    Origin = SkinAssetOrigin.Internal, IsHighResolution = asset.IsHighResolution
                };
                _assetInfo[asset.Texture] = asset;
            }
            return asset;
        }

        private ManiaKeymodeDefinition CreateFallbackMode(int keyCount)
        {
            if (keyCount < 1 || keyCount > 18) throw new ArgumentOutOfRangeException(nameof(keyCount));
            var baseMode = _internalDefinition.Keymodes.TryGetValue(keyCount <= 5 ? 4 : 7, out var exact)
                ? exact : _internalDefinition.Keymodes.Values.FirstOrDefault();
            float baseWidth = baseMode?.Lanes.Count > 0
                ? baseMode.Lanes.Sum(l => l.Width + l.GapAfter) / baseMode.Lanes.Count : 48f;
            var lanes = new List<ManiaLaneDefinition>(keyCount);
            for (int i = 0; i < keyCount; i++)
            {
                ManiaLaneDefinition? source = baseMode?.Lanes.Count > 0 ? baseMode.Lanes[i % baseMode.Lanes.Count] : null;
                lanes.Add(new ManiaLaneDefinition
                {
                    Width = baseWidth * Math.Clamp((baseMode?.KeyCount ?? 4) / (float)keyCount, .65f, 1.35f),
                    GapAfter = 2f,
                    LaneColor = source?.LaneColor,
                    LightColor = source?.LightColor,
                    StageLightColor = source?.StageLightColor,
                    HoldColor = source?.HoldColor
                });
            }
            return new ManiaKeymodeDefinition
            {
                KeyCount = keyCount, Placement = "center", Lanes = lanes,
                DefaultHitPositionRatio = .84f, JudgementLine = true,
                ColumnLineWidths = new float[keyCount + 1], ColumnLines = new bool[keyCount + 1],
                NoteStyle = baseMode?.NoteStyle ?? new SpriteStyleDefinition { Asset = "bar-note", LaneWidthRatio = .94f },
                ReceptorStyle = baseMode?.ReceptorStyle ?? new SpriteStyleDefinition { Asset = "bar-key", PressedAsset = "bar-key-pressed", LaneWidthRatio = .9f, HeightMode = SpriteHeightMode.LaneWidthFraction, HeightValue = .17f },
                LongHeadStyle = baseMode?.LongHeadStyle ?? new SpriteStyleDefinition { Asset = "bar-hold-head", LaneWidthRatio = .94f },
                LongBodyStyle = baseMode?.LongBodyStyle ?? new SpriteStyleDefinition { Asset = "bar-hold-body", LaneWidthRatio = .88f },
                LongTailStyle = baseMode?.LongTailStyle ?? new SpriteStyleDefinition { Asset = "bar-hold-tail", LaneWidthRatio = .94f },
                BodyMode = baseMode?.BodyMode ?? NoteBodyRenderMode.Stretch,
                BodyAnimationReleaseMode = baseMode?.BodyAnimationReleaseMode ?? HoldBodyAnimationReleaseMode.FreezeAtRelease,
                StageAssets = baseMode?.StageAssets ?? new Dictionary<string, string?> { ["hint"] = "bar-stage-hint" },
                LightFramesPerSecond = baseMode?.LightFramesPerSecond ?? 60
            };
        }

        private static string? First(params string?[] names) => names.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));

        private static ManiaSkinDefinition CreateEmergencyDefinition()
        {
            ManiaKeymodeDefinition Build(int keys)
            {
                var lanes = Enumerable.Range(0, keys).Select(_ => new ManiaLaneDefinition { Width = 48, GapAfter = 2 }).ToList();
                return new ManiaKeymodeDefinition
                {
                    KeyCount = keys, Lanes = lanes, ColumnLineWidths = new float[keys + 1], ColumnLines = new bool[keys + 1],
                    NoteStyle = new SpriteStyleDefinition { LaneWidthRatio = .9f },
                    ReceptorStyle = new SpriteStyleDefinition { LaneWidthRatio = .9f, HeightMode = SpriteHeightMode.LaneWidthFraction, HeightValue = .2f },
                    LongHeadStyle = new SpriteStyleDefinition { LaneWidthRatio = .9f },
                    LongBodyStyle = new SpriteStyleDefinition { LaneWidthRatio = .85f },
                    LongTailStyle = new SpriteStyleDefinition { LaneWidthRatio = .9f }
                };
            }
            return new ManiaSkinDefinition
            {
                Id = "internal:emergency", Name = "Nullscent Emergency",
                Provider = SkinProviderKind.Emergency,
                Keymodes = new Dictionary<int, ManiaKeymodeDefinition> { [4] = Build(4), [7] = Build(7) }
            };
        }

        /// <summary>
        /// Resuelve el frame activo de una animación basándose en el tiempo y el framerate de la skin.
        /// </summary>
        public Texture2D? GetAnimationFrame(IReadOnlyList<Texture2D>? animation, double timeMs, int? framesPerSecond = null)
        {
            if (animation == null || animation.Count == 0) return null;
            if (animation.Count == 1) return animation[0];

            if (timeMs < 0) return animation[0];

            int fps = ResolvedSkinAnimation.ResolveFrameRate(
                framesPerSecond ?? _currentDefinition.AnimationFramerate ?? -1, animation.Count);
            return animation[Math.Clamp((int)(timeMs * fps / 1000d) % animation.Count, 0, animation.Count - 1)];
        }

        private ManiaKeymodeDefinition GetInternalProfile(int keyCount)
        {
            if (_internalDefinition.Keymodes.TryGetValue(keyCount, out ManiaKeymodeDefinition? exact))
                return exact;
            return CreateFallbackMode(keyCount);
        }

        /// <summary>
        /// Obtiene la textura de nota para una columna específica.
        /// </summary>
        public Texture2D? GetNoteTexture(int keyCount, int columnIndex)
        {
            var anim = GetNoteAnimation(keyCount, columnIndex);
            return anim != null && anim.Count > 0 ? anim[0] : null;
        }

        public IReadOnlyList<Texture2D>? GetNoteAnimation(int keyCount, int columnIndex)
        {
            ResolvedManiaKeymode mode = GetResolvedKeymode(keyCount);
            int index = Math.Clamp(columnIndex, 0, mode.Lanes.Count - 1);
            return mode.Lanes[index].Note?.Textures;
        }

        /// <summary>
        /// Obtiene la textura de head de LN.
        /// </summary>
        public Texture2D? GetLNHeadTexture(int keyCount, int columnIndex)
        {
            var anim = GetLNHeadAnimation(keyCount, columnIndex);
            return anim != null && anim.Count > 0 ? anim[0] : null;
        }

        public IReadOnlyList<Texture2D>? GetLNHeadAnimation(int keyCount, int columnIndex)
        {
            ResolvedManiaKeymode mode = GetResolvedKeymode(keyCount);
            int index = Math.Clamp(columnIndex, 0, mode.Lanes.Count - 1);
            return mode.Lanes[index].LongHead?.Textures;
        }

        /// <summary>
        /// Obtiene la textura de body de LN.
        /// </summary>
        public Texture2D? GetLNBodyTexture(int keyCount, int columnIndex)
        {
            var anim = GetLNBodyAnimation(keyCount, columnIndex);
            return anim != null && anim.Count > 0 ? anim[0] : null;
        }

        public IReadOnlyList<Texture2D>? GetLNBodyAnimation(int keyCount, int columnIndex)
        {
            ResolvedManiaKeymode mode = GetResolvedKeymode(keyCount);
            int index = Math.Clamp(columnIndex, 0, mode.Lanes.Count - 1);
            return mode.Lanes[index].LongBody?.Textures;
        }

        /// <summary>
        /// Obtiene la textura de tail de LN.
        /// </summary>
        public Texture2D? GetLNTailTexture(int keyCount, int columnIndex)
        {
            var anim = GetLNTailAnimation(keyCount, columnIndex);
            return anim != null && anim.Count > 0 ? anim[0] : null;
        }

        public IReadOnlyList<Texture2D>? GetLNTailAnimation(int keyCount, int columnIndex)
        {
            ResolvedManiaKeymode mode = GetResolvedKeymode(keyCount);
            int index = Math.Clamp(columnIndex, 0, mode.Lanes.Count - 1);
            return mode.Lanes[index].LongTail?.Textures;
        }

        /// <summary>
        /// Obtiene la textura de key (receptor).
        /// </summary>
        public Texture2D? GetKeyTexture(int keyCount, int columnIndex, bool pressed = false)
        {
            var anim = GetKeyAnimation(keyCount, columnIndex, pressed);
            return anim != null && anim.Count > 0 ? anim[0] : null;
        }

        public IReadOnlyList<Texture2D>? GetKeyAnimation(int keyCount, int columnIndex, bool pressed = false)
        {
            ResolvedManiaKeymode mode = GetResolvedKeymode(keyCount);
            int index = Math.Clamp(columnIndex, 0, mode.Lanes.Count - 1);
            return (pressed ? mode.Lanes[index].PressedReceptor : mode.Lanes[index].Receptor)?.Textures;
        }

        /// <summary>
        /// Obtiene la animación de lighting (haz de luz).
        /// </summary>
        public IReadOnlyList<Texture2D>? GetLightingAnimation(int keyCount, int columnIndex)
        {
            ResolvedManiaKeymode mode = GetResolvedKeymode(keyCount);
            int index = Math.Clamp(columnIndex, 0, mode.Lanes.Count - 1);
            return mode.Lanes[index].NoteLighting?.Textures;
        }

        public IReadOnlyList<Texture2D>? GetLightingLAnimation(int keyCount, int columnIndex)
        {
            ResolvedManiaKeymode mode = GetResolvedKeymode(keyCount);
            int index = Math.Clamp(columnIndex, 0, mode.Lanes.Count - 1);
            return mode.Lanes[index].HoldLighting?.Textures;
        }

        public Texture2D? GetLightingLTexture(int keyCount, int columnIndex)
        {
            var anim = GetLightingLAnimation(keyCount, columnIndex);
            return anim != null && anim.Count > 0 ? anim[0] : null;
        }

        public Texture2D? GetLightingTexture(int keyCount, int columnIndex)
        {
            var anim = GetLightingAnimation(keyCount, columnIndex);
            return anim != null && anim.Count > 0 ? anim[0] : null;
        }

        /// <summary>
        /// Obtiene la textura del stage.
        /// </summary>
        public Texture2D? GetStageTexture(int keyCount, string? part = null)
        {
            string key = part ?? "bottom";
            return GetResolvedKeymode(keyCount).StageAssets.TryGetValue(key, out ResolvedSkinAnimation? animation)
                ? animation.FirstFrame : null;
        }

        public IReadOnlyList<Texture2D>? GetStageAnimation(int keyCount, string part)
        {
            return GetResolvedKeymode(keyCount).StageAssets.TryGetValue(part, out ResolvedSkinAnimation? animation)
                ? animation.Textures : null;
        }

        public int GetLightFramePerSecond(int keyCount) => GetManiaProfile(keyCount).LightFramesPerSecond;
        // v2.4 scales mania combo and hitbursts in the 768-high virtual space
        // instead of the 480-high stage space (480 / 768 = 0.625).
        public float GetLegacyHudScale(float layoutScale) => layoutScale * _currentDefinition.LegacyHudScale;

        public IReadOnlyList<Texture2D>? GetHitExplosionAnimation(int keyCount, int columnIndex)
        {
            return GetLightingAnimation(keyCount, columnIndex);
        }

        public Texture2D? GetHitExplosionTexture()
        {
            return GetTexture("hitlighting") ?? GetStageTexture(4, "hint");
        }

        /// <summary>
        /// Traduce los juicios y obtiene su textura mapeada correctamente a los sprites de osu!.
        /// </summary>
        public Texture2D? GetJudgementTexture(int keyCount, string judgement)
        {
            var frames = GetJudgementAnimation(keyCount, judgement);
            return frames is { Count: > 0 } ? frames[0] : null;
        }

        public IReadOnlyList<Texture2D>? GetJudgementAnimation(int keyCount, string judgement)
        {
            string suffix = judgement switch
            {
                "Perfect" => "300g", "Great" => "300", "Good" => "200",
                "Ok" => "100", "Meh" => "50", "Miss" => "0", _ => ""
            };
            if (suffix.Length == 0) return null;
            return GetResolvedKeymode(keyCount).Judgements.TryGetValue(suffix, out ResolvedSkinAnimation? animation)
                ? animation.Textures : null;
        }

        public Texture2D? GetJudgementFrame(int keyCount, string judgement, double elapsedMs)
        {
            string suffix = judgement switch
            {
                "Perfect" => "300g", "Great" => "300", "Good" => "200",
                "Ok" => "100", "Meh" => "50", "Miss" => "0", _ => ""
            };
            return suffix.Length > 0 && GetResolvedKeymode(keyCount).Judgements.TryGetValue(suffix, out ResolvedSkinAnimation? animation)
                ? animation.FrameAt(elapsedMs) : null;
        }

        /// <summary>
        /// Propiedades del layout expuestas desde la skin activa.
        /// </summary>
        private ManiaKeymodeDefinition Profile(int keyCount) => GetManiaProfile(keyCount);
        public float? GetColumnWidth(int keyCount, int columnIndex)
        {
            var lanes = Profile(keyCount).Lanes;
            return columnIndex >= 0 && columnIndex < lanes.Count ? lanes[columnIndex].Width : null;
        }
        public float[]? GetColumnSpacing(int keyCount) => Profile(keyCount).Lanes.Select(lane => lane.GapAfter).ToArray();
        public bool[]? GetColumnLines(int keyCount) => Profile(keyCount).ColumnLines;
        public float? GetColumnStart(int keyCount) => Profile(keyCount).ColumnStart;
        public float? GetWidthForNoteHeightScale(int keyCount) => Profile(keyCount).NoteHeightReferenceWidth;
        public float GetNoteHeightReferenceWidth(int keyCount)
        {
            var config = Profile(keyCount);
            if (config.NoteHeightReferenceWidth is float referenceWidth && referenceWidth > 0f && float.IsFinite(referenceWidth))
                return referenceWidth;
            return config.Lanes.Select(lane => lane.Width).Where(width => float.IsFinite(width) && width > 0)
                .DefaultIfEmpty(48f).Min();
        }
        public float[]? GetColumnLineWidths(int keyCount) => Profile(keyCount).ColumnLineWidths;
        public int? GetHitPosition(int keyCount) => (int?)Profile(keyCount).HitPosition;
        public int? GetLightPosition(int keyCount) => (int?)Profile(keyCount).LightPosition;
        public bool IsLightingEnabled(int keyCount) => Profile(keyCount).ColumnLighting;
        public bool HasJudgementLine(int keyCount) => Profile(keyCount).JudgementLine;
        public bool? GetUpsideDownPreference(int keyCount) => Profile(keyCount).UpsideDown;
        public bool AreKeysUnderNotes(int keyCount) => Profile(keyCount).KeysUnderNotes;
        public int? GetScorePosition(int keyCount) => (int?)Profile(keyCount).ScorePosition;
        public int? GetComboPosition(int keyCount) => (int?)Profile(keyCount).ComboPosition;
        public (byte R, byte G, byte B, byte A)? GetColourBarline(int keyCount) => ToTuple(Profile(keyCount).BarlineColor);
        public (byte R, byte G, byte B, byte A)? GetColourJudgementLine(int keyCount) => ToTuple(Profile(keyCount).JudgementLineColor);
        public (byte R, byte G, byte B, byte A)? GetColourColumnLine(int keyCount) => ToTuple(Profile(keyCount).ColumnLineColor);
        public (byte R, byte G, byte B, byte A)? GetColourBreak(int keyCount) => ToTuple(Profile(keyCount).BreakColor);
        public (byte R, byte G, byte B, byte A)? GetGlobalColourHold(int keyCount) => ToTuple(Profile(keyCount).HoldColor);
        public string GetComboPrefix() => _currentDefinition.ComboPrefix;
        public float GetComboOverlap() => _currentDefinition.ComboOverlap;
        public string GetScorePrefix() => _currentDefinition.ScorePrefix;
        public float GetScoreOverlap() => _currentDefinition.ScoreOverlap;
        internal bool HasGlyph(string prefix, char character) => _resolvedNumberSets.TryGetValue(prefix, out var set)
            && set.Glyphs.TryGetValue(character, out Texture2D? glyph) && glyph != null;
        public float[]? GetLightingNWidths(int keyCount) => Profile(keyCount).LightingNoteWidths;
        public float[]? GetLightingLWidths(int keyCount) => Profile(keyCount).LightingHoldWidths;
        public (byte R, byte G, byte B, byte A)? GetColourLight(int keyCount, int columnIndex)
        {
            var lanes = Profile(keyCount).Lanes;
            return columnIndex >= 0 && columnIndex < lanes.Count ? ToTuple(lanes[columnIndex].LightColor) : null;
        }
        public (byte R, byte G, byte B, byte A)? GetStageLightColour(int keyCount, int columnIndex)
        {
            var lanes = Profile(keyCount).Lanes;
            if (columnIndex < 0 || columnIndex >= lanes.Count) return null;
            ManiaLaneDefinition lane = lanes[columnIndex];
            return ToTuple(lane.StageLightColor ?? lane.LightColor);
        }
        public (byte R, byte G, byte B, byte A)? GetColourHold(int keyCount, int columnIndex)
        {
            var profile = Profile(keyCount);
            var lanes = profile.Lanes;
            return columnIndex >= 0 && columnIndex < lanes.Count
                ? ToTuple(lanes[columnIndex].HoldColor ?? profile.HoldColor) : ToTuple(profile.HoldColor);
        }
        public (byte R, byte G, byte B, byte A)? GetColumnColorMap(int keyCount, int columnIndex)
        {
            var lanes = Profile(keyCount).Lanes;
            return columnIndex >= 0 && columnIndex < lanes.Count ? ToTuple(lanes[columnIndex].LaneColor) : null;
        }
        public NoteBodyRenderMode GetNoteBodyMode(int keyCount, int columnIndex)
        {
            var profile = Profile(keyCount);
            return columnIndex >= 0 && columnIndex < profile.Lanes.Count
                ? profile.Lanes[columnIndex].BodyMode ?? profile.BodyMode : profile.BodyMode;
        }

        private static (byte R, byte G, byte B, byte A)? ToTuple(SkinColor? color) => color is { } value
            ? (value.R, value.G, value.B, value.A) : null;

        public bool FlipNote(int keyCount, int columnIndex, string part, bool downScroll)
        {
            ResolvedManiaKeymode mode = GetResolvedKeymode(keyCount);
            if ((uint)columnIndex < (uint)mode.Lanes.Count)
                return mode.Lanes[columnIndex].Flips.FlipNote(part, downScroll);
            return ManiaSkinRules.FlipNote(mode.Definition, columnIndex, part, downScroll);
        }

        public bool FlipKey(int keyCount, int columnIndex, bool pressed, bool downScroll)
        {
            ResolvedManiaKeymode mode = GetResolvedKeymode(keyCount);
            if ((uint)columnIndex < (uint)mode.Lanes.Count)
                return mode.Lanes[columnIndex].Flips.FlipKey(pressed, downScroll);
            return ManiaSkinRules.FlipKey(mode.Definition, columnIndex, pressed, downScroll);
        }
        public Texture2D? GetScorebarBg() =>
            (_currentDefinition.UsesStableLegacyUnits ? GetTexture("scorebar-bg-mania") : null) ?? GetTexture("scorebar-bg");

        public Texture2D? GetScorebarColour(double time = 0, bool reducedEffects = false)
        {
            var frames = (_currentDefinition.UsesStableLegacyUnits ? GetAnimationFromProvider(_assets, "scorebar-colour-mania") : null)
                ?? GetAnimation("scorebar-colour");
            if (frames is not { Count: > 0 }) return null;
            int rate = ResolvedSkinAnimation.ResolveFrameRate(_currentDefinition.AnimationFramerate ?? -1, frames.Count);
            int frame = reducedEffects || !double.IsFinite(time) ? 0 : (int)(Math.Max(0, time) * rate / 1000 % frames.Count);
            return frames[frame];
        }
        public Texture2D? GetCursorTexture() => GetTexture("cursor");

        /// <summary>
        /// Dibuja un número en pantalla usando texturas del skin con un prefijo dado (ej: "default" para combo).
        /// </summary>
        public bool DrawNumber(SpriteBatch spriteBatch, string text, Vector2 position, string prefix, float scale, float alpha,
            bool centered = true, float spacing = -2f, Color? tint = null, bool rightAligned = false, float verticalStretch = 1f)
        {
            if (!_resolvedNumberSets.TryGetValue(prefix, out ResolvedNumberSet? numberSet)
                || numberSet.MaxLogicalHeight <= 0f || text.Length == 0)
                return false;

            float totalWidth = 0f;
            for (int i = 0; i < text.Length; i++)
            {
                if (!numberSet.Glyphs.TryGetValue(text[i], out Texture2D? texture) || texture == null)
                    return false;
                totalWidth += GetLogicalSize(texture).X * scale + spacing;
            }
            totalWidth -= spacing;

            float currentX = position.X - (rightAligned ? totalWidth : centered ? totalWidth / 2f : 0);
            float centerY = position.Y;
            Color colour = (tint ?? Color.White);
            colour.A = (byte)(colour.A * Math.Clamp(alpha, 0, 1));

            for (int i = 0; i < text.Length; i++)
            {
                Texture2D texture = numberSet.Glyphs[text[i]]!;
                Vector2 logicalSize = GetLogicalSize(texture);
                float width = logicalSize.X * scale;
                float height = logicalSize.Y * scale * verticalStretch;
                spriteBatch.Draw(texture, new Rectangle((int)currentX, (int)(centerY - height / 2f), (int)width, (int)height), colour);
                currentX += width + spacing;
            }

            return true;
        }

        public void Dispose()
        {
            if (!ReferenceEquals(_assets, _internalAssets))
                _assets.Dispose();
            _internalAssets.Dispose();
            _blankTexture?.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
