using WindEngine.App;
using WindEngine.Input;
using WindEngine.Platforms.WP7;

namespace WindEditor
{
    public sealed class Phone : PixelGame
    {
        protected override IPixelApplication CreatePlayer() => new Editor(Assets.Read);

        protected override void HandleInput(PixelViewport area, bool backPressed)
        {
            if (backPressed) { Exit(); return; }
            foreach (InputTouch touch in Input.GetTouchState())
            {
                if (touch.State == InputTouchState.Pressed && area.TryMap(touch.Position.X, touch.Position.Y, out int x, out int y))
                    ((Editor)Player).Click(x, y);
            }
        }
    }
}
