#nullable enable

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Nullscent.Audio;
using Nullscent.Config;
using Nullscent.Core;
using Nullscent.Gameplay;
using Nullscent.Rulesets.Mania.Beatmaps;
using Nullscent.Rulesets.Mania.Mods;
using Nullscent.Rulesets.Mania.Scoring;
using Nullscent.Screens;
using Nullscent.UI;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Nullscent.Rulesets.Mania.UI
{
    public class ManiaResultsScreen : IGameScreen
    {
        private readonly Game1 _game;
        private readonly GraphicsDevice _graphicsDevice;
        private readonly SpriteBatch _spriteBatch;
        private readonly GameStateManager _stateManager;
        private readonly AudioEngine _audioEngine;
        private readonly InputManager _inputManager;
        private readonly GameSettings _settings;

        private readonly ManiaScoreProcessor _scoreProcessor;
        private readonly Beatmap.Beatmap _beatmap;
        private readonly ManiaBeatmap _maniaBeatmap;
        private readonly List<ManiaMod> _activeMods;
        private string? _scoreSaveNotice;

        private TrueTypeFontRenderer? _fontRenderer;
        private KeyboardState _previousKeyboardState;

        public ManiaResultsScreen(
            Game1 game,
            GraphicsDevice graphicsDevice,
            SpriteBatch spriteBatch,
            GameStateManager stateManager,
            AudioEngine audioEngine,
            InputManager inputManager,
            GameSettings settings,
            ManiaScoreProcessor scoreProcessor,
            Beatmap.Beatmap beatmap,
            ManiaBeatmap maniaBeatmap,
            List<ManiaMod> activeMods)
        {
            _game = game;
            _graphicsDevice = graphicsDevice;
            _spriteBatch = spriteBatch;
            _stateManager = stateManager;
            _audioEngine = audioEngine;
            _inputManager = inputManager;
            _settings = settings;
            _scoreProcessor = scoreProcessor;
            _beatmap = beatmap;
            _maniaBeatmap = maniaBeatmap;
            _activeMods = activeMods;
        }

        public void Initialize()
        {
            _fontRenderer = _game.FontRenderer;
            _previousKeyboardState = Keyboard.GetState();

            if (_activeMods.Any(mod => mod is ManiaModAutoplay))
            {
                _scoreSaveNotice = "Autoplay · not saved to local records";
                return;
            }

            // Guardar puntuación localmente
            string modsText = "None";
            if (_activeMods != null && _activeMods.Count > 0)
            {
                modsText = string.Join(",", _activeMods.Select(m => m.Acronym));
            }

            var localScore = new LocalScore
            {
                PlayerName = "Guest",
                Score = (int)_scoreProcessor.Score,
                MaxCombo = _scoreProcessor.MaxCombo,
                Accuracy = _scoreProcessor.AccuracyPercent,
                Grade = _scoreProcessor.Rank.ToString(),
                Mods = modsText,
                Date = System.DateTime.Now
            };

            if (!LocalScoreManager.AddScore(_beatmap.FilePath, localScore, _beatmap.Hash))
                _scoreSaveNotice = "Unable to save this score locally";
        }

        private Task<PreparedManiaMap>? _retry;
        public void Update(GameTime gameTime)
        {
            if (_retry != null)
            {
                if (_retry.IsCompleted) CompleteRetry();
                return;
            }
            var currentKeyboardState = Keyboard.GetState();

            if (IsKeyPressed(currentKeyboardState, Keys.Escape) || (IsKeyPressed(currentKeyboardState, Keys.Enter) &&
                currentKeyboardState.IsKeyUp(Keys.LeftAlt) && currentKeyboardState.IsKeyUp(Keys.RightAlt)))
            {
                ReturnToSongSelect();
            }

            if (IsKeyPressed(currentKeyboardState, Keys.R))
            {
                RetryBeatmap();
            }

            _previousKeyboardState = currentKeyboardState;
        }

        public void Draw(GameTime gameTime)
        {
            if (_fontRenderer == null) return;

            _graphicsDevice.Clear(new Color(15, 15, 20));

            _spriteBatch.Begin();

            int screenWidth = _graphicsDevice.Viewport.Width;
            int screenHeight = _graphicsDevice.Viewport.Height;

            //TITULO
            _fontRenderer.SetFontSize(48);
            _fontRenderer.DrawTextCentered("RESULTS", screenWidth / 2, 40, new Color(255, 102, 171), 1.0f);

            //PUNTAJE
            _fontRenderer.SetFontSize(64);
            _fontRenderer.DrawTextCentered($"{_scoreProcessor.Score:N0}", screenWidth / 2, screenHeight / 2 - 80, Color.White, 1.0f);

            //ACCURACY
            _fontRenderer.SetFontSize(36);
            _fontRenderer.DrawTextCentered($"{_scoreProcessor.AccuracyPercent:F2}%", screenWidth / 2, screenHeight / 2, new Color(255, 102, 171), 1.0f);

            //MAX COMBO
            _fontRenderer.SetFontSize(24);
            _fontRenderer.DrawTextCentered($"Max Combo: {_scoreProcessor.MaxCombo}x", screenWidth / 2, screenHeight / 2 + 60, Color.Cyan, 1.0f);

            //RANK
            _fontRenderer.SetFontSize(128);
            _fontRenderer.DrawText(_scoreProcessor.Rank.ToString(), screenWidth - 200, screenHeight / 2 - 64, Color.Gold, 1.0f);

            //BEATMAP INFO
            _fontRenderer.SetFontSize(18);
            _fontRenderer.DrawTextCentered($"{_beatmap.Metadata.Title} - {_beatmap.Metadata.Artist}", screenWidth / 2, screenHeight - 100, Color.White, 1.0f);
            _fontRenderer.DrawTextCentered($"[{_beatmap.Metadata.Version}] {_maniaBeatmap.KeyCount}K", screenWidth / 2, screenHeight - 75, new Color(180, 180, 200), 1.0f);

            //INSTRUCCIONES
            _fontRenderer.SetFontSize(16);
            _fontRenderer.DrawTextCentered("Enter/Esc: Return to Song Select  |  R: Retry", screenWidth / 2, screenHeight - 30, new Color(180, 180, 200), 1.0f);

            if (_scoreSaveNotice != null)
            {
                _fontRenderer.SetFontSize(16);
                _fontRenderer.DrawTextCentered(_scoreSaveNotice, _graphicsDevice.Viewport.Width / 2,
                    _graphicsDevice.Viewport.Height - 65, Color.White);
            }

            _spriteBatch.End();
        }

        private void ReturnToSongSelect()
        {
            var songSelect = new SongSelectScreen(
                _game,
                _graphicsDevice,
                _spriteBatch,
                _stateManager,
                _audioEngine,
                _inputManager,
                _game.HitSoundPlayer,
                _settings
            );

            _stateManager.ChangeState(GameState.SongSelect, songSelect);
        }

        private void RetryBeatmap() => _retry ??= Task.Run(() => PreparedManiaMap.From(_beatmap, _activeMods));

        private void CompleteRetry()
        {
            var retry = _retry!;
            _retry = null;
            try
            {
                var gameplay = new ManiaGameplayScreen(_game, _graphicsDevice, _spriteBatch, _stateManager,
                    _audioEngine, _inputManager, _game.HitSoundPlayer, _settings, retry.GetAwaiter().GetResult(), _activeMods);
                _stateManager.ChangeState(GameState.Gameplay, gameplay);
            }
            catch (System.Exception ex) { _game.Notify("No se pudo reiniciar el mapa.", NoticeKind.Error, ex); }
        }

        private bool IsKeyPressed(KeyboardState currentState, Keys key)
        {
            return currentState.IsKeyDown(key) && _previousKeyboardState.IsKeyUp(key);
        }

        public void Cleanup()
        {
            _audioEngine.Stop();
        }
    }
}
