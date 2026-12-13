using System;
using System.IO;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Audio;
using WindEngine.Input;
using WindEngine.App;
using WindEngine.Platforms.WP7;

namespace Flipside.Desktop
{
    public sealed class Phone : PixelGame
    {
        protected override IPixelApplication CreatePlayer() => new GameState(false);
        protected override void OnDeactivated(object sender, EventArgs args)
        {
            if (Player is GameState game && game.Racing) game.Escape();
            base.OnDeactivated(sender, args);
        }

        protected override void HandleInput(PixelViewport area, bool backPressed)
        {
            GameState game = (GameState)Player;
            if (backPressed)
            {
                if (game.Screen == "title") Exit();
                else game.Escape();
                return;
            }
            byte a = 0, b = 0;
            foreach (InputTouch touch in Input.GetTouchState())
            {
                if (touch.State != InputTouchState.Pressed && touch.State != InputTouchState.Moved) continue;
                if (!area.TryMap(touch.Position.X, touch.Position.Y, out int x, out int y)) continue;
                if (!game.Racing || y < 44)
                {
                    if (touch.State == InputTouchState.Pressed) { game.Point(x, y, true); return; }
                    continue;
                }
                byte control = x < game.Width / 3 ? (byte)1 : x >= game.Width * 2 / 3 ? (byte)2 : (byte)4;
                if (game.Views == 2 && y >= game.Height / 2) b |= control;
                else a |= control;
            }
            game.Controls(a, b);
        }
    }

    sealed class MediaPlayer
    {
        readonly SoundEffect sound;
        readonly SoundEffectInstance voice;
        public MediaPlayer(string name)
        {
            using (var file = TitleContainer.OpenStream("audio/" + name.Replace('\\', '/') + ".wav"))
                sound = SoundEffect.FromStream(file);
            voice = sound.CreateInstance();
        }
        public void Loop() { voice.IsLooped = true; voice.Volume = .45f; }
        public void Play() { if (voice.State == SoundState.Paused) voice.Resume(); else voice.Play(); }
        public void Pause() => voice.Pause();
        public void Stop() => voice.Stop();
        public void Close() { voice.Dispose(); sound.Dispose(); }
    }
}
