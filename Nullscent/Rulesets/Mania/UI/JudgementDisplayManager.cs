#nullable enable

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Nullscent.Rulesets.Mania.Judgements;
using Nullscent.UI;
using Nullscent.Skin;
using System;

namespace Nullscent.Rulesets.Mania.UI
{
    /// <summary>
    /// Gestor central para la visualización de juicios y combos (similar a osu!mania).
    /// Recibe eventos de juicio y renderiza un único elemento visual centrado.
    /// </summary> 
    public class JudgementDisplayManager : IDisposable
    {
        private readonly SpriteBatch _spriteBatch;
        private readonly TrueTypeFontRenderer? _fontRenderer;

        // Juicio activo actualmente (se muestra un único juicio a la vez, estilo osu!stable)
        private readonly QueuedJudgement _activeJudgement = new();
        private bool _hasActiveJudgement;
        private readonly object _lock = new(); // Objeto para control de concurrencia

        // Posición en pantalla (generalmente el centro del playfield)
        public Vector2 Position { get; set; }
        public Vector2 ComboPosition { get; set; }
        public int KeyCount { get; set; }
        public float LayoutScale { get; set; } = 1f;

        // Tiempo de vida visual de cada juicio en pantalla (en milisegundos)
        private const double DISPLAY_LIFETIME = 800;

        // =========================================================
        // EVENTOS
        // Evento disparado cada vez que se registra un juicio.
        // Parámetros: HitResult (resultado), double (desfase en ms), double (tiempo actual)
        // =========================================================
        public event Action<HitResult, double, double>? JudgementOccurred;
        public event Action<HitResult, double, double, int, Rulesets.Mania.Scoring.HitNoteKind>? DetailedJudgementOccurred;

        public JudgementDisplayManager(SpriteBatch spriteBatch, TrueTypeFontRenderer? fontRenderer)
        {
            _spriteBatch = spriteBatch;
            _fontRenderer = fontRenderer;
        }

        /// <summary>
        /// Encola un nuevo juicio para ser mostrado en pantalla y notifica a los suscriptores.
        /// </summary>
        public void EnqueueJudgement(
            HitResult result,
            double offsetMs,
            double time,
            int column = -1,
            Rulesets.Mania.Scoring.HitNoteKind noteKind = Rulesets.Mania.Scoring.HitNoteKind.Unknown)
        {
            lock (_lock)
            {
                _activeJudgement.Result = result;
                _activeJudgement.Time = time;
                _hasActiveJudgement = true;
            }

            // Notificar a los componentes externos (ej. HitErrorBar y analítica por columna/LN)
            JudgementOccurred?.Invoke(result, offsetMs, time);
            DetailedJudgementOccurred?.Invoke(result, offsetMs, time, column, noteKind);
        }

        public void Update(double currentTime)
        {
            lock (_lock)
            {
                if (_hasActiveJudgement && currentTime - _activeJudgement.Time > DISPLAY_LIFETIME)
                {
                    _hasActiveJudgement = false;
                }
            }
        }

        internal void Draw(double currentTime, SkinManager? skinManager, ComboCounterPresentation combo, Color? holdComboColour)
        {
            bool legacyHud = skinManager?.CurrentDefinition.UsesStableLegacyUnits == true;
            // Dibujar el juicio activo
            lock (_lock)
            {
                if (_hasActiveJudgement)
                {
                    double age = currentTime - _activeJudgement.Time;
                    if (age >= 0 && age <= DISPLAY_LIFETIME)
                    {
                        float scale = 1.0f;
                        float alpha = 1.0f;

                        // Animación de pop-up con rebote
                        if (age < 80)
                        {
                            float t = (float)(age / 80.0);
                            scale = MathHelper.Lerp(0.7f, 1.3f, t);
                        }
                        else if (age < 150)
                        {
                            float t = (float)((age - 80.0) / 70.0);
                            scale = MathHelper.Lerp(1.3f, 1.0f, t);
                        }
                        else if (age < 500)
                        {
                            scale = 1.0f;
                        }
                        else
                        {
                            float t = (float)((age - 500.0) / (DISPLAY_LIFETIME - 500.0));
                            scale = MathHelper.Lerp(1.0f, 0.9f, t);
                            alpha = MathHelper.Lerp(1.0f, 0.0f, t);
                        }

                        // Desplazamiento vertical hacia arriba (drift de 40px)
                        float driftY = (float)(age / DISPLAY_LIFETIME) * 40.0f;
                        int textY = (int)(Position.Y + 15 - driftY);
                        if (legacyHud)
                        {
                            scale = 1f;
                            textY = (int)Position.Y;
                            if (legacyHud) alpha = (float)Math.Clamp((220d - age) / 40d, 0, 1);
                        }

                        Texture2D? judgementTexture = skinManager?.GetJudgementFrame(KeyCount, _activeJudgement.Result.ToString(), age);
                        if (judgementTexture != null)
                        {
                            // Legacy hitbursts have their own short animation and are
                            // centred on ScorePosition. General HUD drift/pop is internal.
                            float skinScale = skinManager!.GetLegacyHudScale(LayoutScale);
                            var (hitScale, hitAlpha) = HitBurstTransform(age, _activeJudgement.Result == HitResult.Miss);
                            Vector2 logicalSize = skinManager!.GetLogicalSize(judgementTexture);
                            int texW = (int)(logicalSize.X * skinScale * hitScale);
                            int texH = (int)(logicalSize.Y * skinScale * hitScale);
                            var destRect = new Rectangle((int)Position.X - texW / 2, (int)Position.Y - texH / 2, texW, texH);
                            if (hitAlpha > 0)
                                _spriteBatch.Draw(judgementTexture, destRect, new Color(255, 255, 255, (int)(255 * hitAlpha)));
                        }
                        else if (_fontRenderer != null && alpha > 0)
                        {
                            string text = GetTextForResult(_activeJudgement.Result);
                            _fontRenderer.SetFontSize(48);
                            Color color = GetColorForResult(_activeJudgement.Result) * alpha;
                            _fontRenderer.DrawTextCentered(text, (int)Position.X, textY, color, scale);
                        }
                    }
                }
            }

            // osu! shows the previous combo briefly when it breaks.
            if (combo.BreakProgress < 1f)
            {
                float progress = combo.BreakProgress;
                float breakAlpha = 0.8f * (1f - progress);
                float breakScale = (1f + 3f * progress) * (skinManager?.GetLegacyHudScale(LayoutScale) ?? LayoutScale);
                var configuredBreakColour = skinManager?.GetColourBreak(KeyCount);
                Color breakColour = configuredBreakColour is { } custom
                    ? new Color(custom.R, custom.G, custom.B, custom.A) : Color.Red;
                string breakText = combo.BreakText;

                _spriteBatch.End();
                _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Additive);
                bool drawn = skinManager?.DrawNumber(_spriteBatch, breakText, ComboPosition,
                    skinManager.GetComboPrefix(), breakScale, breakAlpha,
                    spacing: -skinManager.GetComboOverlap() * breakScale, tint: breakColour) ?? false;
                _spriteBatch.End();
                _spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.NonPremultiplied);
                if (!drawn && _fontRenderer != null)
                {
                    _fontRenderer.SetFontSize(36);
                    _fontRenderer.DrawTextCentered(breakText, (int)ComboPosition.X, (int)ComboPosition.Y,
                        breakColour * breakAlpha, breakScale);
                }
            }

            // The skin's hold colour applies while a long note is being held.
            if (combo.Displayed > 0)
            {
                float comboAlpha = legacyHud ? 1f : 1f - (float)Math.Clamp((combo.InactiveMs - 1000) / 1000, 0, 1);

                if (comboAlpha > 0f)
                {
                    float drawScale = skinManager?.GetLegacyHudScale(LayoutScale) ?? LayoutScale;
                    bool drawn = skinManager != null && skinManager.DrawNumber(_spriteBatch, combo.Text,
                        ComboPosition, skinManager.GetComboPrefix(), drawScale, comboAlpha,
                        spacing: -skinManager.GetComboOverlap() * drawScale, tint: holdComboColour ?? Color.White,
                        verticalStretch: combo.Stretch);
                    if (!drawn && _fontRenderer != null)
                    {
                        _fontRenderer.SetFontSize(36);
                        _fontRenderer.DrawTextCentered(combo.Text, ComboPosition,
                            (holdComboColour ?? Color.White) * comboAlpha, new Vector2(1f, combo.Stretch));
                    }
                }
            }
        }

        // A scale/alpha change on the existing sprite costs no additional draw call.
        // Reduced effects may skip extra combo/lighting layers, not the hit feedback itself.
        internal static (float Scale, float Alpha) HitBurstTransform(double age, bool miss)
        {
            float scale;
            if (miss)
                scale = MathHelper.Lerp(1.2f, 1f, 1f - MathF.Pow(1f - (float)Math.Clamp(age / 100, 0, 1), 2));
            else if (age < 40)
                scale = MathHelper.Lerp(.8f, 1f, (float)(age / 40));
            else if (age < 80)
                scale = MathHelper.Lerp(.85f, .7f, (float)((age - 40) / 40));
            else
                scale = MathHelper.Lerp(.7f, .4f, MathF.Pow((float)Math.Clamp((age - 180) / 40, 0, 1), 2));

            float fadeIn = (float)Math.Clamp(age / 20, 0, 1);
            float fadeOut = (float)Math.Clamp((age - 180) / 40, 0, 1);
            return (scale, (1f - (1f - fadeIn) * (1f - fadeIn)) * (1f - fadeOut * fadeOut));
        }

        private string GetTextForResult(HitResult result)
        {
            return result switch
            {
                HitResult.Perfect => "MAX",
                HitResult.Great => "300",
                HitResult.Good => "200",
                HitResult.Ok => "100",
                HitResult.Meh => "50",
                HitResult.Miss => "Miss",
                _ => ""
            };
        }

        /// <summary>
        /// Retorna el color correspondiente según el tipo de juicio.
        /// </summary>
        private Color GetColorForResult(HitResult result)
        {
            return result switch
            {
                HitResult.Perfect => new Color(84, 200, 255),   // Cyan / Celeste MAX
                HitResult.Great => new Color(255, 220, 0),      // Yellow / Gold 300
                HitResult.Good => new Color(100, 255, 100),     // Green 200
                HitResult.Ok => new Color(255, 150, 50),        // Orange 100
                HitResult.Meh => new Color(180, 100, 255),      // Purple 50
                HitResult.Miss => new Color(255, 50, 50),       // Red Miss
                _ => Color.White
            };
        }

        public void Dispose()
        {
            _hasActiveJudgement = false;
        }

        // Estructura interna para almacenar datos de juicios encolados
        private class QueuedJudgement
        {
            public HitResult Result { get; set; }
            public double Time { get; set; }
        }
    }
}
